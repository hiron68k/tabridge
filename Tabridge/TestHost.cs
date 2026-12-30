using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Tabridge;

/// <summary>
/// テストモード（開発用）。<c>Tabridge.exe --test [--settings 設定ファイル]</c> で起動すると、
/// フォーカスを奪わずに表示し、名前付きパイプ <c>Tabridge.Test</c> で JSON の命令を受け付ける。
/// マウスやキーボードの入力を使わずに操作・撮影できるので、同じPCで作業している人の邪魔にならない。
/// 命令は 1行1つの JSON（例: {"cmd":"navigate","path":"C:\\"}）、応答も 1行の JSON。
/// </summary>
public static class TestHost
{
    public const string PipeName = "Tabridge.Test";

    public static bool Enabled { get; private set; }

    public static void ParseArgs()
    {
        var args = Environment.GetCommandLineArgs();
        Enabled = args.Contains("--test");
        var i = Array.IndexOf(args, "--settings");
        if (i >= 0 && i + 1 < args.Length) AppSettings.PathOverride = args[i + 1];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, // 未配置の要素の Infinity でも state が落ちないように
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Start(MainWindow window)
    {
        new Thread(() => Serve(window)) { IsBackground = true, Name = "Tabridge.TestHost" }.Start();
    }

    private static void Serve(MainWindow window)
    {
        while (true)
        {
            using var pipe = new NamedPipeServerStream(
                PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
            pipe.WaitForConnection();
            try
            {
                // using は try の内側に置く（切断済みのパイプへの Flush で Dispose が例外を投げるため）
                var utf8 = new UTF8Encoding(false);
                using var reader = new StreamReader(pipe, utf8);
                using var writer = new StreamWriter(pipe, utf8) { AutoFlush = true };
                while (reader.ReadLine() is { } line)
                    writer.WriteLine(RunOnUi(window, line).GetAwaiter().GetResult());
            }
            catch (IOException)
            {
                // クライアントが切断した。次の接続を待つ
            }
        }
    }

    /// <summary>命令を UI スレッドで実行し、応答の JSON を返す。</summary>
    private static Task<string> RunOnUi(MainWindow window, string line)
    {
        var tcs = new TaskCompletionSource<string>();
        window.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var reply = await HandleAsync(window, line);
                // 状態を変える命令は、一覧の読み込みが落ち着くまで待ってから応答する（wait:false で待たない）
                if (WaitsForLoad(line)) await window.TestSettledAsync();
                tcs.SetResult(reply);
            }
            catch (Exception ex)
            {
                tcs.SetResult(Reply(false, new { error = $"{ex.GetType().Name}: {ex.Message}" }));
            }
        });
        return tcs.Task;
    }

    private static bool WaitsForLoad(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        var cmd = root.GetProperty("cmd").GetString();
        if (cmd is "state" or "quit") return false;
        return !(root.TryGetProperty("wait", out var w) && w.ValueKind == JsonValueKind.False);
    }

    private static string Reply(bool ok, object? data = null)
        => JsonSerializer.Serialize(new { ok, data }, JsonOptions);

    private static async Task<string> HandleAsync(MainWindow w, string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        string Str(string name) => root.GetProperty(name).GetString() ?? "";
        double Dbl(string name) => root.GetProperty(name).GetDouble();
        int Int(string name) => root.GetProperty(name).GetInt32();
        List<string> Paths() => root.TryGetProperty("paths", out var ps) && ps.ValueKind == JsonValueKind.Array
            ? ps.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
        bool Bool(string name, bool dflt = false) => root.TryGetProperty(name, out var v) ? v.GetBoolean() : dflt;

        switch (Str("cmd"))
        {
            case "state":
                return Reply(true, w.TestSnapshot());
            case "navigate":
                w.TestNavigate(Str("path"));
                break;
            case "address-go": w.TestAddressGo(Str("text")); break;
            case "back": w.TestBack(); break;
            case "forward": w.TestForward(); break;
            case "up": w.TestUp(); break;
            case "new-tab": w.TestNewTab(root.TryGetProperty("path", out var p) ? p.GetString() : null); break;
            case "mouse":
                return Reply(true, w.TestMouse(Str("button"), root.TryGetProperty("name", out var nm) ? nm.GetString() : null));
            case "scroll":
                w.TestScroll(root.GetProperty("offset").GetDouble());
                break;
            case "select":
                return Reply(true, w.TestSelect(root.TryGetProperty("name", out var sel) ? sel.GetString() : null));
            case "ctx-items":
                return Reply(true, w.TestContextItems(Paths(), root.TryGetProperty("folder", out var cf) ? cf.GetString() : null));
            case "ctx-invoke":
                return Reply(true, await w.TestContextInvoke(Str("verb"), Paths(), root.TryGetProperty("folder", out var cf2) ? cf2.GetString() : null));
            case "hit": return Reply(true, w.TestHit(root.GetProperty("x").GetDouble(), root.GetProperty("y").GetDouble()));
            case "save-frame": { var r = await w.SaveFrameAsync(Str("dest")); return Reply(r is not null, r ?? w.TestStatusText); }
            case "paste-image": return Reply(await w.PasteImageAsync(Str("folder"), Str("dest")), null);
            case "ctx-new":
                return Reply(true, await w.TestContextNew(Str("name")));
            case "ctx-popup":
                return Reply(true, await w.TestContextPopupAsync(Paths(), Int("x"), Int("y"), Int("ms")));
            case "rename":
                return Reply(true, w.TestRename(Str("path"), Str("name")));
            case "begin-rename":   // 名前を省略すると選択中の1件（F2と同じ）
                return Reply(true, w.TestBeginRename(root.TryGetProperty("name", out var brn) ? brn.GetString() : null));
            case "edit-text": w.TestEditSetText(Str("text")); break;
            case "edit-commit": // other を付けると、その名前の行を押して確定したのと同じ
                w.TestEditCommit(root.TryGetProperty("other", out var ec) ? ec.GetString() : null); break;
            case "edit-cancel": w.EndRename(commit: false); break;
            case "slow-click": return Reply(true, w.TestSlowClick(Str("name")));
            case "cancel-pending": w.TestCancelPending(); break;
            case "preview-do": return Reply(true, w.TestPreviewCommand(Str("action"), root.TryGetProperty("value", out var pv) && pv.ValueKind == JsonValueKind.Number ? pv.GetDouble() : 0));
            case "font-box": w.TestFontBox(Int("index")); break;
            case "key": return Reply(true, w.TestKey(Str("keys"), useFocus: root.TryGetProperty("focus", out var fm) && fm.GetString() == "real"));
            case "type": return Reply(true, w.TestType(Str("text")));
            case "group-rename":   // 名前を省略すると編集中のまま。commit:false で編集中のままにする
                return Reply(true, w.TestGroupRename(Int("index"), root.TryGetProperty("name", out var gn) ? gn.GetString() : null, Bool("commit", true)));
            case "group-edit-cancel": w.TestGroupEditCancel(); break;
            case "group-look":   // index、color（名前か none）、icon（番号）。どちらも省略できる
                return Reply(true, w.TestGroupLook(Int("index"), root.TryGetProperty("color", out var gc) ? gc.GetString() : null,
                    root.TryGetProperty("icon", out var gi) ? gi.GetInt32() : null));
            case "group-close": return Reply(true, await w.TestGroupCloseAsync(Int("index"), Str("answer")));
            case "group-close-dismiss": w.TestConfirmDismiss(); break;
            case "tree-rename": return Reply(true, w.TestBeginTreeRename(Str("path")));
            case "tree-edit-text": w.TestTreeEditSetText(Str("text")); break;
            case "tree-edit-commit": w.EndTreeRename(commit: true); break;
            case "tree-edit-cancel": w.EndTreeRename(commit: false); break;
            case "tree-expand": return Reply(w.TestTreeExpand(Str("path")), null);
            case "tree-collapse": return Reply(w.TestTreeCollapse(Str("path")), null);
            case "tree-names": return Reply(true, w.TestTreeNames(Str("path")));
            case "group-menu": return Reply(true, w.TestGroupMenu(Int("index")));
            case "search": w.TestSearch(Str("text")); break;
            case "sort-click": await w.TestSortClick(Str("column")); break;   // 列ヘッダーのクリック（name|modified|type|size）
            case "calc-size": {
                var ps = Paths();
                var target = ps.Count > 0 ? ps : [w.TestCurrentPath()];
                if (Bool("wait", true)) await w.CalculateSizeAsync(target);
                else _ = w.CalculateSizeAsync(target); // 待たずに開始（計算中の状態・中断の確認用）
                break;
            }   // 右クリック「サイズを計算」と同じ
            case "location-click": return Reply(true, w.TestLocationClick(Str("name"), Str("kind")));
            case "click-empty": return Reply(true, w.TestClickEmpty(Bool("below", true), root.TryGetProperty("button", out var cb) ? cb.GetString() ?? "left" : "left", Bool("ctrl")));
            case "pc-open": return Reply(true, w.TestPcOpen(Str("path")));
            case "pc-remember": w.TestPcRemember(Str("letter"), Str("remote")); break;
            case "select-tab": w.TestSelectTab(Int("index")); break;
            case "bookmark-toggle": w.ToggleBookmark(); break;
            case "bookmark-add": BookmarkStore.Toggle(Str("path")); break;
            case "bookmark-reset": BookmarkStore.Reset(); break;
            case "pin-tab": w.TestTogglePin(Int("index")); break;
            case "tab-to-group": return Reply(true, w.TestTabToGroup(Int("tab"), Int("group"), Bool("copy", false)));
            case "tab-menu": return Reply(true, w.TestTabMenu(Int("index"), Bool("invoke", false)));
            case "crumb-click": w.TestCrumbClick(Int("index")); break;
            case "crumb-children": return Reply(true, w.TestCrumbChildren(Int("index")));
            case "address-edit": w.TestCrumbEmptyClick(); break;
            case "address-cancel": w.TestAddressCancel(); break;
            case "tab-dblclick": w.TestTabDoubleClick(Int("index")); break;
            case "close-tab": w.TestCloseTab(Int("index")); break;
            case "move-tab": w.TestMoveTab(Int("from"), Int("to")); break;
            case "add-group": w.TestAddGroup(); break;
            case "group-start": { var err = w.ApplyGroupStart(Str("path")); return Reply(err is null, err); }
            case "select-group": w.TestSelectGroup(Int("index")); break;
            case "preview": w.TestSetPreview(Bool("on")); break;
            case "band": return Reply(true, w.TestBand(Dbl("x1"), Dbl("y1"), Dbl("x2"), Dbl("y2"), Bool("ctrl")));
            case "settings-apply": { var err = w.TestApplySettings(root.GetProperty("seconds").EnumerateArray().Select(x => x.GetInt32()).ToArray(), root.GetProperty("keys").EnumerateArray().Select(x => x.GetString() ?? "")); return Reply(err is null, err); }
            case "behavior-apply": { var err = w.TestApplyBehavior(root.GetProperty("set").EnumerateArray().Select(x => x.GetString() ?? "")); return Reply(err is null, err); }
            case "settings-dialog": return Reply(true, await w.TestSettingsDialogAsync(Str("mode")));
            case "col-drag": return Reply(true, w.TestColumnDrag(Int("id"), Dbl("from"), Dbl("to")));
            case "col-resize": ColumnLayout.Instance.Resize(Int("id"), Dbl("delta")); return Reply(true, w.TestColumnState());
            case "col-props": return Reply(true, await w.TestPropertyListAsync(Str("filter")));
            case "col-dialog": return Reply(true, await w.TestColumnDialogAsync(Str("mode")));
            case "col-menu": return Reply(true, w.TestColumnMenu());
            case "col-state": return Reply(true, w.TestColumnState());
            case "col-show": w.SetColumnVisible(Int("id"), Bool("visible")); return Reply(true, w.TestColumnState());
            case "rotate": return Reply(true, w.TestRotate(Str("op")));
            case "rotate-save": { var r = await w.SaveRotatedAsync(false, Str("dest")); return Reply(r is not null, r); }
            case "theme": w.TestTheme(Str("name")); break;
            case "viewer-size": w.TestViewerSize(Int("index")); break;
            case "resize": w.TestResize(Int("width"), Int("height")); break;
            case "maximize": w.TestMaximize(true); break;
            case "restore": w.TestMaximize(false); break;
            case "drop":
                var sources = root.GetProperty("sources").EnumerateArray().Select(x => x.GetString()!).ToList();
                return Reply(await w.TestDropAsync(sources, Str("dest"), Bool("move", true)));
            case "drop-over": return Reply(true, w.TestDropOver(Str("kind"), Str("key")));
            case "drop-menu":
                return Reply(true, await w.TestDropMenuAsync(Str("choice"), Bool("canMove", true)));
            case "shot":
                await w.TestScreenshotAsync(Str("file"));
                break;
            case "quit":
                w.Close();
                break;
            default:
                return Reply(false, new { error = $"不明な命令: {Str("cmd")}" });
        }
        return Reply(true);
    }
}
