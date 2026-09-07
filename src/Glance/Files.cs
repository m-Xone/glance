using System.IO.Compression;
using System.Text;

namespace Glance;

internal static class Files
{
    public const int MaxTextBytes = 2_000_000;

    /// <summary>Read a text file with BOM / UTF-8 / UTF-16 / ANSI detection. Returns (text, truncated).</summary>
    public static (string text, bool truncated) ReadText(string path, int limit = MaxTextBytes)
    {
        byte[] raw;
        using (var fs = File.OpenRead(path))
        {
            var len = (int)Math.Min(fs.Length, limit + 1);
            raw = new byte[len];
            int read = 0;
            while (read < len) { int r = fs.Read(raw, read, len - read); if (r <= 0) break; read += r; }
            if (read < len) Array.Resize(ref raw, read);
        }
        bool truncated = raw.Length > limit;
        if (truncated) Array.Resize(ref raw, limit);
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) return (Encoding.UTF8.GetString(raw, 3, raw.Length - 3), truncated);
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE) return (Encoding.Unicode.GetString(raw, 2, raw.Length - 2), truncated);
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF) return (Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2), truncated);
        // UTF-16 LE without BOM: lots of zero high bytes
        if (raw.Length >= 4 && raw[1] == 0 && raw[3] == 0 && raw[0] != 0) return (Encoding.Unicode.GetString(raw), truncated);
        try { return (new UTF8Encoding(false, true).GetString(raw), truncated); }
        catch (DecoderFallbackException) { return (Encoding.Latin1.GetString(raw), truncated); }
    }

    public static bool LooksLikeText(string path, int probe = 8192)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[probe];
            int n = fs.Read(buf, 0, probe);
            if (n == 0) return true;
            int bad = 0;
            for (int i = 0; i < n; i++)
            {
                byte b = buf[i];
                if (b == 0) return false;
                if (b < 9 || (b > 13 && b < 32)) bad++;
            }
            return bad < n * 0.02;
        }
        catch { return false; }
    }

    public static string HumanSize(long n)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = n; int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{n} B" : $"{v:0.#} {units[u]}";
    }

    // ---------------------------------------------------------------- CSV / TSV
    public const int MaxRows = 5000, MaxCols = 256;

    public static List<(string name, List<string[]> rows)> ReadCsv(string path)
    {
        var (text, _) = ReadText(path, 5_000_000);
        char delim = path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : Sniff(text);
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = false; }
                else cell.Append(c);
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == delim) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                rows.Add(row.Take(MaxCols).ToArray()); row = new List<string>();
                if (rows.Count >= MaxRows) break;
            }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.Take(MaxCols).ToArray()); }
        return new() { (Path.GetFileName(path), rows) };
    }

    static char Sniff(string text)
    {
        var sample = text.Length > 20000 ? text[..20000] : text;
        var lines = sample.Split('\n').Take(20).ToList();
        char best = ','; int bestScore = -1;
        foreach (var d in new[] { ',', ';', '\t', '|' })
        {
            var counts = lines.Where(l => l.Length > 0).Select(l => l.Count(ch => ch == d)).ToList();
            if (counts.Count == 0 || counts[0] == 0) continue;
            int score = counts.Count(cnt => cnt == counts[0]) * 10 + counts[0];
            if (score > bestScore) { bestScore = score; best = d; }
        }
        return best;
    }

    // ---------------------------------------------------------------- ZIP
    public static (List<(string name, long size)> entries, int total) ZipListing(string path, int limit = 500)
    {
        using var z = ZipFile.OpenRead(path);
        var list = z.Entries.Take(limit).Select(e => (e.FullName, e.Length)).ToList();
        return (list, z.Entries.Count);
    }
}
