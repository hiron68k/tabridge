namespace Tabridge;

/// <summary>
/// webm / mkv の映像トラックの「表示サイズ」（DisplayWidth/Height）を読む。
/// MediaPlayer は符号化上の大きさ（例 1440x1080）しか返さず、表示サイズ（例 1920x1080＝16:9）を無視するため、
/// そのまま使うと縦長（横長）に歪む。ファイルの先頭だけを読み、Tracks → TrackEntry → Video を辿る。
/// </summary>
internal static class MatroskaInfo
{
    private const int ReadLimit = 4 * 1024 * 1024;

    // 要素ID（先頭のマーカービットを含む形）
    private const uint IdSegment = 0x18538067, IdTracks = 0x1654AE6B, IdTrackEntry = 0xAE, IdVideo = 0xE0, IdCluster = 0x1F43B675;
    private const uint IdPixelW = 0xB0, IdPixelH = 0xBA, IdDispW = 0x54B0, IdDispH = 0x54BA, IdDispUnit = 0x54B2;

    public readonly record struct Size(long PixelW, long PixelH, long DisplayW, long DisplayH);

    public static Size? TryRead(string path)
    {
        try
        {
            byte[] buf;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                buf = new byte[(int)Math.Min(fs.Length, ReadLimit)];
                var read = 0;
                while (read < buf.Length) { var n = fs.Read(buf, read, buf.Length - read); if (n <= 0) break; read += n; }
                if (read < buf.Length) Array.Resize(ref buf, read);
            }
            long pw = 0, ph = 0, dw = 0, dh = 0, unit = 0;
            var found = false;
            Walk(buf, 0, buf.Length, 0, ref pw, ref ph, ref dw, ref dh, ref unit, ref found);
            if (!found || pw <= 0 || ph <= 0) return null;
            if (unit != 0 || dw <= 0 || dh <= 0) { dw = pw; dh = ph; } // 単位がピクセル以外（％・縦横比など）は扱わない
            return new Size(pw, ph, dw, dh);
        }
        catch (Exception) { return null; }
    }

    private static void Walk(byte[] b, int pos, int end, int depth, ref long pw, ref long ph, ref long dw, ref long dh, ref long unit, ref bool found)
    {
        while (pos < end && !found)
        {
            if (!ReadId(b, ref pos, out var id)) return;
            if (!ReadSize(b, ref pos, out var size, out var unknown)) return;
            var dataEnd = unknown ? end : (int)Math.Min(end, pos + size);
            switch (id)
            {
                case IdCluster: found = pw > 0; return; // ここから先は映像データ。トラック情報は読み終えているはず
                case IdSegment or IdTracks or IdTrackEntry:
                    Walk(b, pos, dataEnd, depth + 1, ref pw, ref ph, ref dw, ref dh, ref unit, ref found);
                    break;
                case IdVideo:
                    pw = ph = dw = dh = unit = 0;
                    Walk(b, pos, dataEnd, depth + 1, ref pw, ref ph, ref dw, ref dh, ref unit, ref found);
                    if (pw > 0) { found = true; return; } // 最初の映像トラック
                    break;
                case IdPixelW: pw = ReadUInt(b, pos, dataEnd); break;
                case IdPixelH: ph = ReadUInt(b, pos, dataEnd); break;
                case IdDispW: dw = ReadUInt(b, pos, dataEnd); break;
                case IdDispH: dh = ReadUInt(b, pos, dataEnd); break;
                case IdDispUnit: unit = ReadUInt(b, pos, dataEnd); break;
            }
            pos = dataEnd;
        }
    }

    private static bool ReadId(byte[] b, ref int pos, out uint id)
    {
        id = 0;
        if (pos >= b.Length) return false;
        var first = b[pos];
        var len = first >= 0x80 ? 1 : first >= 0x40 ? 2 : first >= 0x20 ? 3 : first >= 0x10 ? 4 : 0;
        if (len == 0 || pos + len > b.Length) return false;
        for (var i = 0; i < len; i++) id = (id << 8) | b[pos + i];
        pos += len;
        return true;
    }

    private static bool ReadSize(byte[] b, ref int pos, out long size, out bool unknown)
    {
        size = 0; unknown = false;
        if (pos >= b.Length) return false;
        var first = b[pos];
        var len = 1;
        while (len <= 8 && (first & (0x80 >> (len - 1))) == 0) len++;
        if (len > 8 || pos + len > b.Length) return false;
        size = first & (0xFF >> len);
        var allOnes = size == (0xFF >> len);
        for (var i = 1; i < len; i++) { size = (size << 8) | b[pos + i]; allOnes &= b[pos + i] == 0xFF; }
        unknown = allOnes;
        pos += len;
        return true;
    }

    private static long ReadUInt(byte[] b, int pos, int end)
    {
        long v = 0;
        for (var i = pos; i < end && i < pos + 8; i++) v = (v << 8) | b[i];
        return v;
    }
}
