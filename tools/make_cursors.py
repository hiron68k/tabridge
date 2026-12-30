"""プレビューの「前へ（＜）／次へ（＞）」カーソルを作り、Tabridge/Assets/Cursors.dll（リソースのみの DLL）に入れる。

WinUI の InputCursor は、標準の形か、モジュールのカーソルリソース（InputDesktopResourceCursor.CreateFromModule）しか使えない。
そこで、空の .NET DLL を作り、Win32 の UpdateResource でカーソル（RT_CURSOR / RT_GROUP_CURSOR）を書き込む。
リソース ID: 101 = 次へ（＞）、102 = 前へ（＜）、103 = 透明（カーソルを消す）。サイズは 32/48/64px（画面の倍率に近いものが選ばれる）。
使い方: python -X utf8 tools/make_cursors.py   （PIL と dotnet が必要）
"""
import ctypes, os, shutil, struct, subprocess, sys, tempfile
from ctypes import wintypes
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "Tabridge", "Assets", "Cursors.dll")
SIZES = (32, 48, 64)
IDS = {"next": 101, "prev": 102, "blank": 103}   # blank＝透明（動画再生中にマウスが止まったとき、カーソルを消す）


def draw(direction: str, size: int) -> Image.Image:
    """白い太い山括弧に黒い縁取り。背景は透明。direction="blank" は完全に透明（何も描かない）。"""
    if direction == "blank":
        return Image.new("RGBA", (size, size), (0, 0, 0, 0))
    k = 8                                    # 8倍で描いて縮小（なめらかに）
    big = size * k
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    cx, cy = big / 2, big / 2
    h, w = big * 0.34, big * 0.20            # 山括弧の高さ（半分）と幅
    sign = 1 if direction == "next" else -1
    pts = [(cx - sign * w, cy - h), (cx + sign * w, cy), (cx - sign * w, cy + h)]
    ow, iw = big * 0.30, big * 0.17          # 縁取りと白の線の太さ
    for col, wd in (((0, 0, 0, 255), ow), ((255, 255, 255, 255), iw)):
        d.line(pts, fill=col, width=int(wd), joint="curve")
        for p in pts:                        # 端と角を丸く（線の太さの半分の円）
            r = wd / 2 - 1
            d.ellipse([p[0] - r, p[1] - r, p[0] + r, p[1] + r], fill=col)
    return img.resize((size, size), Image.LANCZOS)


def cursor_image_data(img: Image.Image) -> bytes:
    """RT_CURSOR のデータ: ホットスポット(x,y) + DIB（高さは2倍、32bpp BGRA 下から上、続けて AND マスク）。"""
    w, h = img.size
    hdr = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    px = img.convert("RGBA")
    rows = []
    for y in range(h - 1, -1, -1):
        rows.append(b"".join(struct.pack("<BBBB", b, g, r, a) for r, g, b, a in (px.getpixel((x, y)) for x in range(w))))
    # 透明はアルファで表すので AND マスクは0。ただしアルファがすべて0の画像（透明カーソル）は Windows が「アルファ無し」とみなし、
    # AND マスク(0=不透明)と色(黒)で描いて黒い四角になる。そこで全面透明のときは AND マスクを全部1（画面をそのまま通す）にする。
    fully_transparent = all(a == 0 for _, _, _, a in px.getdata())
    mask = (b"\xff" if fully_transparent else b"\x00") * (((w + 31) // 32) * 4 * h)
    return struct.pack("<HH", w // 2, h // 2) + hdr + b"".join(rows) + mask


def build_stub(tmp: str) -> str:
    proj = os.path.join(tmp, "stub")
    os.makedirs(proj)
    open(os.path.join(proj, "Cursors.csproj"), "w").write(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework>'
        "<AssemblyName>Cursors</AssemblyName><GenerateAssemblyInfo>false</GenerateAssemblyInfo>"
        "<DebugType>none</DebugType></PropertyGroup></Project>")
    open(os.path.join(proj, "M.cs"), "w").write("namespace TabridgeCursors { internal static class Marker { } }")
    subprocess.run(["dotnet", "build", "-c", "Release", "-o", os.path.join(proj, "out")], cwd=proj, check=True, capture_output=True)
    return os.path.join(proj, "out", "Cursors.dll")


def main():
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.BeginUpdateResourceW.restype = wintypes.HANDLE
    k32.BeginUpdateResourceW.argtypes = [wintypes.LPCWSTR, wintypes.BOOL]
    k32.UpdateResourceW.argtypes = [wintypes.HANDLE, ctypes.c_void_p, ctypes.c_void_p, wintypes.WORD, ctypes.c_void_p, wintypes.DWORD]
    k32.EndUpdateResourceW.argtypes = [wintypes.HANDLE, wintypes.BOOL]

    with tempfile.TemporaryDirectory() as tmp:
        dll = build_stub(tmp)
        h = k32.BeginUpdateResourceW(dll, False)
        assert h, ctypes.get_last_error()
        next_id = 1
        for name, group_id in IDS.items():
            entries = b""
            for size in SIZES:
                data = cursor_image_data(draw(name, size))
                buf = ctypes.create_string_buffer(data, len(data))
                assert k32.UpdateResourceW(h, 1, next_id, 0, buf, len(data)), ctypes.get_last_error()   # RT_CURSOR
                # グループ項目: 幅, 高さ(2倍), planes, bitcount, バイト数, RT_CURSOR の ID
                entries += struct.pack("<HHHHIH", size, size * 2, 1, 32, len(data), next_id)
                next_id += 1
            group = struct.pack("<HHH", 0, 2, len(SIZES)) + entries
            buf = ctypes.create_string_buffer(group, len(group))
            assert k32.UpdateResourceW(h, 12, group_id, 0, buf, len(group)), ctypes.get_last_error()   # RT_GROUP_CURSOR
        assert k32.EndUpdateResourceW(h, False), ctypes.get_last_error()
        os.makedirs(os.path.dirname(OUT), exist_ok=True)
        shutil.copyfile(dll, OUT)
    print("wrote", OUT, os.path.getsize(OUT), "bytes")


if __name__ == "__main__":
    sys.exit(main())
