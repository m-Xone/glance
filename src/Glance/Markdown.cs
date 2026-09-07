using System.Text;
using System.Text.RegularExpressions;

namespace Glance;

/// <summary>Small dependency-free Markdown → HTML converter (CommonMark-ish subset + tables + fenced code).</summary>
internal static class Markdown
{
    public static string ToHtml(string md)
    {
        var lines = md.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        var para = new List<string>();
        int i = 0;

        void FlushPara()
        {
            if (para.Count == 0) return;
            sb.Append("<p>").Append(Inline(string.Join("\n", para))).Append("</p>\n");
            para.Clear();
        }

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            // fenced code
            var fence = Regex.Match(line, @"^\s*(```+|~~~+)\s*([\w+-]*)");
            if (fence.Success)
            {
                FlushPara();
                var lang = fence.Groups[2].Value;
                var code = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith(fence.Groups[1].Value[0].ToString().PadLeft(3, fence.Groups[1].Value[0])))
                    code.Append(lines[i++]).Append('\n');
                i++;
                var body = Highlighter.ToHtml(code.ToString(), lang);
                sb.Append("<pre><code>").Append(body).Append("</code></pre>\n");
                continue;
            }
            if (string.IsNullOrWhiteSpace(line)) { FlushPara(); i++; continue; }
            var h = Regex.Match(line, @"^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$");
            if (h.Success)
            {
                FlushPara();
                int lvl = h.Groups[1].Value.Length;
                sb.Append($"<h{lvl}>").Append(Inline(h.Groups[2].Value)).Append($"</h{lvl}>\n");
                i++; continue;
            }
            if (Regex.IsMatch(line, @"^\s{0,3}([-*_])(\s*\1){2,}\s*$")) { FlushPara(); sb.Append("<hr>\n"); i++; continue; }
            // setext headings
            if (para.Count > 0 && Regex.IsMatch(line, @"^\s{0,3}(=+|-+)\s*$"))
            {
                var text = string.Join("\n", para); para.Clear();
                sb.Append(line.TrimStart()[0] == '=' ? "<h1>" : "<h2>").Append(Inline(text)).Append(line.TrimStart()[0] == '=' ? "</h1>\n" : "</h2>\n");
                i++; continue;
            }
            if (trimmed.StartsWith(">"))
            {
                FlushPara();
                var inner = new StringBuilder();
                while (i < lines.Length && lines[i].TrimStart().StartsWith(">"))
                    inner.Append(Regex.Replace(lines[i++], @"^\s*>\s?", "")).Append('\n');
                sb.Append("<blockquote>").Append(ToHtml(inner.ToString())).Append("</blockquote>\n");
                continue;
            }
            if (Regex.IsMatch(line, @"^\s*([-*+]|\d+[.)])\s+"))
            {
                FlushPara();
                i = List(lines, i, sb, IndentOf(line));
                continue;
            }
            if (line.Contains('|') && i + 1 < lines.Length && Regex.IsMatch(lines[i + 1], @"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$"))
            {
                FlushPara();
                var header = Cells(line);
                var aligns = Cells(lines[i + 1]).Select(c => c.StartsWith(':') && c.EndsWith(':') ? "center" : c.EndsWith(':') ? "right" : "left").ToList();
                sb.Append("<table><thead><tr>");
                for (int c = 0; c < header.Count; c++) sb.Append($"<th style='text-align:{Al(aligns, c)}'>").Append(Inline(header[c])).Append("</th>");
                sb.Append("</tr></thead><tbody>");
                i += 2;
                while (i < lines.Length && lines[i].Contains('|') && !string.IsNullOrWhiteSpace(lines[i]))
                {
                    var cells = Cells(lines[i++]);
                    sb.Append("<tr>");
                    for (int c = 0; c < Math.Max(cells.Count, header.Count); c++)
                        sb.Append($"<td style='text-align:{Al(aligns, c)}'>").Append(c < cells.Count ? Inline(cells[c]) : "").Append("</td>");
                    sb.Append("</tr>");
                }
                sb.Append("</tbody></table>\n");
                continue;
            }
            if (line.StartsWith("    ") || line.StartsWith("\t"))
            {
                if (para.Count == 0)
                {
                    var code = new StringBuilder();
                    while (i < lines.Length && (lines[i].StartsWith("    ") || lines[i].StartsWith("\t") || string.IsNullOrWhiteSpace(lines[i])))
                    {
                        code.Append(lines[i].Length >= 4 ? lines[i].Substring(lines[i].StartsWith("\t") ? 1 : 4) : "").Append('\n');
                        i++;
                    }
                    sb.Append("<pre><code>").Append(Html.Escape(code.ToString().TrimEnd('\n'))).Append("</code></pre>\n");
                    continue;
                }
            }
            para.Add(line.Trim());
            i++;
        }
        FlushPara();
        return sb.ToString();
    }

    static string Al(List<string> aligns, int c) => c < aligns.Count ? aligns[c] : "left";

    static int IndentOf(string s) => s.Length - s.TrimStart().Length;

    static List<string> Cells(string line)
    {
        var t = line.Trim();
        if (t.StartsWith("|")) t = t[1..];
        if (t.EndsWith("|")) t = t[..^1];
        return Regex.Split(t, @"(?<!\\)\|").Select(c => c.Trim()).ToList();
    }

    static int List(string[] lines, int i, StringBuilder sb, int indent)
    {
        var first = Regex.Match(lines[i], @"^\s*(?:([-*+])|(\d+)[.)])\s+");
        bool ordered = first.Groups[2].Success;
        sb.Append(ordered ? "<ol>" : "<ul>");
        while (i < lines.Length)
        {
            var m = Regex.Match(lines[i], @"^(\s*)(?:([-*+])|(\d+)[.)])\s+(.*)$");
            if (!m.Success || m.Groups[1].Value.Length != indent) break;
            var item = new StringBuilder(m.Groups[4].Value);
            i++;
            // continuation / nested
            while (i < lines.Length)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    if (i + 1 < lines.Length && IndentOf(lines[i + 1]) > indent) { i++; continue; }
                    break;
                }
                var nm = Regex.Match(lines[i], @"^(\s*)(?:([-*+])|(\d+)[.)])\s+");
                if (nm.Success && nm.Groups[1].Value.Length > indent)
                {
                    var nested = new StringBuilder();
                    i = List(lines, i, nested, nm.Groups[1].Value.Length);
                    item.Append(nested);
                    continue;
                }
                if (nm.Success) break;
                if (IndentOf(lines[i]) > indent) { item.Append(' ').Append(lines[i].Trim()); i++; continue; }
                break;
            }
            var text = item.ToString();
            var task = Regex.Match(text, @"^\[( |x|X)\]\s+");
            if (task.Success)
                text = $"<input type='checkbox' disabled{(task.Groups[1].Value != " " ? " checked" : "")}> " + text[task.Length..];
            sb.Append("<li>").Append(InlineKeepingHtmlLists(text)).Append("</li>");
        }
        sb.Append(ordered ? "</ol>\n" : "</ul>\n");
        return i;
    }

    static string InlineKeepingHtmlLists(string text)
    {
        int idx = text.IndexOf("<ul>", StringComparison.Ordinal);
        int idx2 = text.IndexOf("<ol>", StringComparison.Ordinal);
        if (idx < 0 || (idx2 >= 0 && idx2 < idx)) idx = idx2;
        if (idx < 0) return Inline(text);
        return Inline(text[..idx]) + text[idx..];
    }

    public static string Inline(string s)
    {
        var codes = new List<string>();
        s = Regex.Replace(s, @"(`+)(.+?)\1", m => { codes.Add("<code>" + Html.Escape(m.Groups[2].Value.Trim()) + "</code>"); return $"{codes.Count - 1}"; });
        s = Html.Escape(s);
        s = Regex.Replace(s, @"!\[([^\]]*)\]\(([^)\s]+)(?:\s+&quot;[^&]*&quot;)?\)", "<img alt=\"$1\" src=\"$2\">");
        s = Regex.Replace(s, @"\[([^\]]+)\]\(([^)\s]+)(?:\s+&quot;[^&]*&quot;)?\)", "<a href=\"$2\">$1</a>");
        s = Regex.Replace(s, @"(?<![\w*])\*\*\*(?=\S)(.+?)(?<=\S)\*\*\*", "<strong><em>$1</em></strong>");
        s = Regex.Replace(s, @"(?<![\w*])\*\*(?=\S)(.+?)(?<=\S)\*\*", "<strong>$1</strong>");
        s = Regex.Replace(s, @"(?<![\w_])__(?=\S)(.+?)(?<=\S)__", "<strong>$1</strong>");
        s = Regex.Replace(s, @"(?<![\w*])\*(?=\S)(.+?)(?<=\S)\*", "<em>$1</em>");
        s = Regex.Replace(s, @"(?<![\w_])_(?=\S)(.+?)(?<=\S)_(?!\w)", "<em>$1</em>");
        s = Regex.Replace(s, @"~~(.+?)~~", "<del>$1</del>");
        s = Regex.Replace(s, @"(?<![""'>=])\b(https?://[^\s<]+[^\s<.,;:!?)])", "<a href=\"$1\">$1</a>");
        s = s.Replace("  \n", "<br>\n");
        s = Regex.Replace(s, "(\\d+)", m => codes[int.Parse(m.Groups[1].Value)]);
        return s;
    }
}

internal static class Html
{
    public static string Escape(string s) => System.Net.WebUtility.HtmlEncode(s);
}
