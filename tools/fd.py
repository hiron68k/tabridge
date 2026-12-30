"""Tabridge のテスト用クライアント（マウス・キーボード・フォーカスを使わない）。

使い方（PowerShell から）:
  python tools/fd.py start [--settings 設定ファイル] [--rect X,Y,W,H]   起動（フォーカスを奪わない）
  python tools/fd.py state                                              状態を JSON で表示
  python tools/fd.py navigate C:\\Windows                               フォルダへ移動
  python tools/fd.py shot out.png                                       ウィンドウの中身を PNG に保存
  python tools/fd.py drop DEST SRC [SRC...] [--copy]                    ファイルを移動（--copy でコピー）
  python tools/fd.py mouse middle NAME                                  中クリックを再現（back / forward も可）
  python tools/fd.py select NAME                                        一覧の行を選択（プレビュー確認用）
  python tools/fd.py ctx-items [PATH...]                                右クリックメニューの項目名（表示しない）
  python tools/fd.py ctx-invoke VERB [PATH...]                          メニューの動詞を実行（copy / paste など）
  python tools/fd.py save-frame DEST                                    表示中の動画の今のフレームを画像で保存（ダイアログなし）
  python tools/fd.py paste-image FOLDER DEST                            クリップボードの画像を保存（ダイアログなし）
  python tools/fd.py ctx-new NAME                                       「新規作成」を実行（NewFolder か項目名の一部）
  python tools/fd.py raw '{"cmd":"back"}'                               任意の命令
  python tools/fd.py quit                                               終了（設定が保存される）

命令の一覧は Tabridge/TestHost.cs の HandleAsync を参照。
"""
import ctypes
import json
import os
import subprocess
import sys
import tempfile
import time

PIPE = r"\\.\pipe\Tabridge.Test"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXE = os.path.join(ROOT, "Tabridge", "bin", "x64", "Debug", "net9.0-windows10.0.19041.0", "Tabridge.exe")


def connect(timeout=20.0):
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            return open(PIPE, "r+b", buffering=0)
        except OSError:
            time.sleep(0.3)
    raise SystemExit("Tabridge のテストモードに接続できません（start 済みですか？）")


def send(cmd, **kw):
    kw["cmd"] = cmd
    with connect() as f:
        f.write((json.dumps(kw, ensure_ascii=False) + "\n").encode("utf-8"))
        line = b""
        while not line.endswith(b"\n"):
            chunk = f.read(65536)
            if not chunk:
                break
            line += chunk
    return json.loads(line.decode("utf-8"))


def sub_display_rect():
    """サブディスプレイ（プライマリでないモニター）の物理座標。無ければ None。"""
    from ctypes import wintypes
    ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))

    class MI(ctypes.Structure):
        _fields_ = [("cbSize", wintypes.DWORD), ("rcMonitor", wintypes.RECT),
                    ("rcWork", wintypes.RECT), ("dwFlags", wintypes.DWORD)]

    found = []
    cb = ctypes.WINFUNCTYPE(ctypes.c_int, wintypes.HMONITOR, wintypes.HDC,
                            ctypes.POINTER(wintypes.RECT), wintypes.LPARAM)

    def f(h, dc, r, l):
        mi = MI()
        mi.cbSize = ctypes.sizeof(MI)
        ctypes.windll.user32.GetMonitorInfoW(h, ctypes.byref(mi))
        if not mi.dwFlags & 1:
            m = mi.rcMonitor
            found.append((m.left, m.top, m.right, m.bottom))
        return 1

    ctypes.windll.user32.EnumDisplayMonitors(None, None, cb(f), 0)
    return found[0] if found else None


def start(args):
    settings = None
    rect = None
    i = 0
    while i < len(args):
        if args[i] == "--settings":
            settings = args[i + 1]; i += 2
        elif args[i] == "--rect":
            rect = [int(v) for v in args[i + 1].split(",")]; i += 2
        else:
            i += 1
    if settings is None:  # 本物の設定（%APPDATA%）には触れない
        settings = os.path.join(tempfile.gettempdir(), "tabridge-test-settings.json")
        if os.path.exists(settings):
            os.remove(settings)
    if rect is None:
        sub = sub_display_rect()
        rect = [sub[0] + 70, sub[1] + 43, 1200, 800] if sub else [100, 100, 1200, 800]
    if not os.path.exists(settings):
        os.makedirs(os.path.dirname(os.path.abspath(settings)), exist_ok=True)
        with open(settings, "w", encoding="utf-8") as f:
            json.dump({"Window": {"X": rect[0], "Y": rect[1], "Width": rect[2], "Height": rect[3],
                                  "Maximized": False}}, f)
    si = subprocess.STARTUPINFO()
    si.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    si.wShowWindow = 4  # SW_SHOWNOACTIVATE（念のため。アプリ側でもフォーカスを奪わない）
    subprocess.Popen([EXE, "--test", "--settings", settings], startupinfo=si)
    connect().close()
    print("started; settings =", settings)


def main():
    sys.stdout.reconfigure(encoding="utf-8")  # 日本語のコンソール（cp932）でも JSON を UTF-8 で出す
    if len(sys.argv) < 2:
        print(__doc__)
        return
    cmd, args = sys.argv[1], sys.argv[2:]
    if cmd == "start":
        start(args)
        return
    if cmd == "raw":
        out = json.loads(args[0])
        res = send(out.pop("cmd"), **out)
    elif cmd == "shot":
        res = send("shot", file=os.path.abspath(args[0]))
    elif cmd == "drop-menu":  # drop-menu copy|move|cancel [nomove]（右ドラッグのメニューを出して選ぶ）
        res = send("drop-menu", choice=args[0], canMove="nomove" not in args)
    elif cmd == "drop":
        move = "--copy" not in args
        rest = [a for a in args if a != "--copy"]
        res = send("drop", dest=rest[0], sources=rest[1:], move=move)
    elif cmd == "drop-over":  # drop-over row|tree|tab|group|none キー（そこへ落とすとしたときの行き先を返し、枠を出す）
        res = send("drop-over", kind=args[0], key=args[1] if len(args) > 1 else "")
    elif cmd == "navigate-nowait":  # 読み込みの完了を待たずに応答（UIが止まっていないかの確認用）
        res = send("navigate", path=args[0], wait=False)
    elif cmd == "address-go":  # address-go 文字列（アドレス欄に入力して Enter 相当。引用符・%VAR%・/ ・大文字小文字・ファイルのパスなどを整える）
        res = send("address-go", text=args[0] if args else "")
    elif cmd in ("navigate", "new-tab"):
        res = send(cmd, path=args[0])
    elif cmd in ("select-tab", "close-tab", "select-group", "pin-tab", "tab-dblclick", "crumb-click", "crumb-children"):
        res = send(cmd, index=int(args[0]))
    elif cmd == "tab-menu":  # tab-menu 番号 [invoke]（タブの右クリックメニューの項目名。invoke で実行）
        res = send("tab-menu", index=int(args[0]), invoke="invoke" in args[1:])
    elif cmd == "preview-do":  # preview-do fit|actual|in|out|wheel|next|prev|click-left|click-right|pan|resize [値]
        res = send("preview-do", action=args[0], value=float(args[1]) if len(args) > 1 else 0)
    elif cmd == "font-box":  # font-box 0|1|2（小・中・大。選択ボックスで選ぶ）
        res = send("font-box", index=int(args[0]))
    elif cmd == "bookmark-add":  # bookmark-add パス（ブックマークに足す／あれば外す。動画の選択は不要）
        res = send("bookmark-add", path=args[0])
    elif cmd in ("bookmark-toggle", "bookmark-reset"):
        res = send(cmd)
    elif cmd == "tab-to-group":  # tab-to-group タブ番号 グループ番号 [copy]
        res = send("tab-to-group", tab=int(args[0]), group=int(args[1]), copy="copy" in args[2:])
    elif cmd == "move-tab":  # move-tab 元の番号 先の番号
        res = send("move-tab", **{"from": int(args[0]), "to": int(args[1])})
    elif cmd == "mouse":  # mouse middle|back|forward [一覧の行やツリーのノードの名前]
        res = send("mouse", button=args[0], name=args[1] if len(args) > 1 else None)
    elif cmd == "select":  # select [一覧の行の名前]（省略で選択解除）
        res = send("select", name=args[0] if args else None)
    elif cmd == "ctx-items":  # ctx-items [パス...]（省略で今のフォルダーの空き領域）
        res = send("ctx-items", paths=args)
    elif cmd == "ctx-invoke":  # ctx-invoke 動詞 [パス...]（copy / paste / delete など。パス省略で空き領域）
        res = send("ctx-invoke", verb=args[0], paths=args[1:])
    elif cmd == "save-frame":  # save-frame 保存先（表示中の動画の今のフレーム。ダイアログなし）
        res = send("save-frame", dest=args[0])
    elif cmd == "paste-image":  # paste-image フォルダー 保存先（クリップボードの画像を保存。ダイアログなし）
        res = send("paste-image", folder=args[0], dest=args[1])
    elif cmd == "ctx-new":  # ctx-new 名前（「新規作成」の項目。NewFolder か項目名の一部）
        res = send("ctx-new", name=args[0])
    elif cmd == "rename":  # rename パス 新しい名前
        res = send("rename", path=args[0], name=args[1])
    elif cmd == "begin-rename":  # begin-rename [名前]（その場編集を開始。省略で選択中＝F2）
        res = send("begin-rename", **({"name": args[0]} if args else {}))
    elif cmd == "edit-text":  # edit-text 文字列（編集中の TextBox の中身を書き換える）
        res = send("edit-text", text=args[0])
    elif cmd == "edit-commit":  # edit-commit [別の行の名前]（その行を押して確定したのと同じ）
        res = send("edit-commit", **({"other": args[0]} if args else {}))
    elif cmd == "edit-cancel":
        res = send("edit-cancel")
    elif cmd == "slow-click":  # slow-click 名前（選択済みの名前を遅めにクリック→待ってから編集開始）
        res = send("slow-click", name=args[0])
    elif cmd == "cancel-pending":  # 編集開始待ちを取り消す（ダブルクリックが来た状態の再現）
        res = send("cancel-pending")
    elif cmd == "key":  # key ctrl+c / key alt+left / key delete（ショートカットを押したことにする）
        res = send("key", keys=args[0])
    elif cmd == "hit":  # hit x y（その座標の一番上にある部品）
        res = send("hit", x=float(args[0]), y=float(args[1]))
    elif cmd == "type":  # type abc（一覧で文字を打ったことにする）
        res = send("type", text=args[0])
    elif cmd == "group-rename":  # group-rename 番号 [新しい名前] [--edit]（--edit は確定せず編集中のままにする）
        extra = [a for a in args if a != "--edit"]
        kw = {"index": int(extra[0]), "commit": "--edit" not in args}
        if len(extra) > 1:
            kw["name"] = extra[1]
        res = send("group-rename", **kw)
    elif cmd == "group-look":  # group-look 番号 [色の名前|none] [アイコン番号]
        kw = {"index": int(args[0])}
        if len(args) > 1 and args[1] != "-": kw["color"] = args[1]
        if len(args) > 2: kw["icon"] = int(args[2])
        res = send("group-look", **kw)
    elif cmd == "group-close":  # group-close 番号 yes|no|show（show＝ダイアログを出したまま戻る）
        res = send("group-close", index=int(args[0]), answer=args[1])
    elif cmd in ("tree-rename", "tree-names"):  # tree-rename パス（右クリックの「名前の変更」相当）／tree-names パス（子ノードの名前）
        res = send(cmd, path=args[0])
    elif cmd == "tree-edit-text":
        res = send(cmd, text=args[0])
    elif cmd == "group-menu":
        res = send("group-menu", index=int(args[0]))
    elif cmd == "group-edit-cancel":
        res = send("group-edit-cancel")
    elif cmd == "calc-size":  # calc-size [パス…] [--nowait]（右クリックの「サイズを計算」。省略＝今のフォルダー。--nowait＝待たずに開始）
        nowait = "--nowait" in args
        res = send("calc-size", paths=[a for a in args if a != "--nowait"], wait=not nowait)
    elif cmd == "sort-click":  # sort-click name|modified|type|size（列ヘッダーのクリック。同じ列をもう一度で降順）
        res = send("sort-click", column=args[0])
    elif cmd == "search":  # search 文字列（今のフォルダー以下を検索。引数なしで解除）
        res = send("search", text=args[0] if args else "")
    elif cmd == "location-click":  # location-click 名前 [double|middle]（検索結果の薄い「場所」文字を、ダブルクリック／中クリックしたのと同じ）
        res = send("location-click", name=args[0], kind=args[1] if len(args) > 1 else "double")
    elif cmd == "click-empty":  # click-empty [below|right]（一覧のファイルのない所を左クリックしたのと同じ。選択が外れたら true）
        # click-empty [below|right] [left|right|middle] [ctrl]
        res = send("click-empty", below=("right" not in args[:1]),
                   button=next((a for a in args[1:] if a in ("left", "right", "middle")), "left"), ctrl="ctrl" in args)
    elif cmd == "pc-remember":  # pc-remember Z \\server\share（テスト用の「覚えている接続」。レジストリは触らない）
        res = send("pc-remember", letter=args[0], remote=args[1])
    elif cmd == "pc-open":  # pc-open ドライブのパス（PCビューのタイルをダブルクリックしたのと同じ）
        res = send("pc-open", path=args[0])
    elif cmd == "scroll":  # scroll 縦のオフセット（一覧）
        res = send("scroll", offset=float(args[0]))
    elif cmd == "band":  # band X1 Y1 X2 Y2 [ctrl]（一覧の座標で、空きから押す→ドラッグ→離す）
        res = send("band", x1=float(args[0]), y1=float(args[1]), x2=float(args[2]), y2=float(args[3]), ctrl="ctrl" in args[4:])
    elif cmd in ("tree-expand", "tree-collapse"):  # tree-expand／tree-collapse パス（ツリーのノードを開く／折りたたむ）
        res = send(cmd, path=args[0])
    elif cmd == "group-start":  # group-start [パス]（新規グループの初期フォルダー。省略＝ホーム）
        res = send("group-start", path=args[0] if args else "")
    elif cmd == "settings-apply":  # settings-apply 小,中,大 [id=キー ...]（例: 5,20,90 seekBack=J rotCw=R rot180=。id は KeyActions、空＝未設定）
        res = send("settings-apply", seconds=[int(v) for v in args[0].split(",")], keys=args[1:])
    elif cmd == "behavior-apply":  # behavior-apply wheel=seek|volume|zoom autoplay=on|off nodup=on|off film=on|off viewer=large|medium|detail pos=right|bottom
        res = send("behavior-apply", set=args)
    elif cmd == "settings-dialog":  # settings-dialog show|hide
        res = send("settings-dialog", mode=args[0])
    elif cmd == "col-drag":  # col-drag id(1=更新日時,2=種類,3=サイズ) fromX toX（ヘッダー内の x）
        res = send("col-drag", id=int(args[0]), **{"from": float(args[1]), "to": float(args[2])})
    elif cmd == "col-resize":  # col-resize id delta（列の幅を変える。0=名前）
        res = send("col-resize", id=int(args[0]), delta=float(args[1]))
    elif cmd == "col-props":  # col-props [検索する文字]（「その他」で選べる項目）
        res = send("col-props", filter=args[0] if args else "")
    elif cmd == "col-dialog":  # col-dialog show|filter:文字|check:正式名|uncheck:正式名|ok|cancel|state
        res = send("col-dialog", mode=args[0])
    elif cmd == "col-menu":  # 列ヘッダーの右クリックメニューの項目
        res = send("col-menu")
    elif cmd == "col-state":
        res = send("col-state")
    elif cmd == "col-show":  # col-show id 0|1
        res = send("col-show", id=int(args[0]), visible=args[1] == "1")
    elif cmd == "rotate":  # rotate cw|ccw|180|flipH|flipV|reset
        res = send("rotate", op=args[0])
    elif cmd == "rotate-save":  # rotate-save 保存先（元のパスと同じなら上書き。確認ダイアログなし）
        res = send("rotate-save", dest=args[0])
    elif cmd == "theme":  # theme light|dark|default（ウィンドウの中身のテーマを切り替える。OS の設定は変えない）
        res = send("theme", name=args[0])
    elif cmd == "viewer-size":  # viewer-size 0|1（大・中。選択ボックスで選ぶ）
        res = send("viewer-size", index=int(args[0]))
    elif cmd == "preview":
        res = send("preview", on=args[0] in ("on", "1", "true"))
    elif cmd in ("maximize", "restore"):  # ウィンドウの最大化／元に戻す
        res = send(cmd)
    elif cmd == "resize":
        res = send("resize", width=int(args[0]), height=int(args[1]))
    else:
        res = send(cmd)
    print(json.dumps(res, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
