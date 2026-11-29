using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Glance;

/// <summary>Minimal OpenXML readers: .docx → HTML, .pptx → HTML slides, .xlsx → rows. No external libraries.</summary>
internal static class Office
{
    static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    static readonly XNamespace PKG = "http://schemas.openxmlformats.org/package/2006/relationships";
    static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    const double EmuPerPx = 9525.0;

    public const string BaseCss = @"<style>
html,body{margin:0;padding:0;background:#ececec;}
.sheet{background:#fff;max-width:8.5in;margin:24px auto;padding:1in;box-shadow:0 1px 6px rgba(0,0,0,.18);font-family:Calibri,'Segoe UI',Arial,sans-serif;font-size:11pt;line-height:1.45;color:#111;}
.sheet img{max-width:100%;height:auto;}
.sheet table{border-collapse:collapse;margin:8px 0;}
.sheet td,.sheet th{border:1px solid #bbb;padding:3px 6px;vertical-align:top;}
.sheet h1{font-size:20pt}.sheet h2{font-size:16pt}.sheet h3{font-size:13pt}
.sheet p{margin:0 0 8pt 0}
.md{font-family:-apple-system,'Segoe UI',Helvetica,Arial,sans-serif;font-size:15px;line-height:1.6;}
.md pre{background:#f6f8fa;padding:12px;border-radius:6px;overflow:auto;font-size:13px;}
.md code{font-family:Consolas,'Cascadia Mono',monospace;background:#f0f0f0;padding:1px 4px;border-radius:3px;}
.md pre code{background:none;padding:0;}
.md blockquote{border-left:4px solid #ddd;margin:0;padding:0 14px;color:#555;}
.md table{border-collapse:collapse;}.md td,.md th{border:1px solid #ccc;padding:4px 10px;}
.md a{color:#0366d6;}.md img{max-width:100%;}
.md h1,.md h2{border-bottom:1px solid #eaecef;padding-bottom:.3em;}
.md input[type=checkbox]{margin-right:6px;}
</style>";

    // Everything read from a document is untrusted: only well-formed values may reach markup.
    static readonly Regex HexColor = new("^#[0-9A-Fa-f]{3,8}$", RegexOptions.CultureInvariant);
    static readonly Regex NamedColor = new("^[A-Za-z]{1,30}$", RegexOptions.CultureInvariant);
    static readonly Regex HexChar = new("^[0-9A-Fa-f]{1,6}$", RegexOptions.CultureInvariant);
    static readonly Regex FontName = new(@"^[\p{L}\p{N} ._-]{1,80}$", RegexOptions.CultureInvariant);
    static string SafeColor(string? c) => c != null && (HexColor.IsMatch(c) || NamedColor.IsMatch(c)) ? c : "";
    static string SpanAttr(string? v) => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 1000 ? $" colspan='{n}'" : "";

    public static string Wrap(string body, string cls = "") =>
        $"<!doctype html><html><head><meta charset='utf-8'>{BaseCss}</head><body><div class='sheet {cls}'>{body}</div></body></html>";

    // ---------------------------------------------------------------- package helpers
    sealed class Pkg : IDisposable
    {
        public readonly ZipArchive Zip;
        public Pkg(string path) => Zip = ZipFile.OpenRead(path);
        public XDocument? Xml(string part)
        {
            var e = Zip.GetEntry(part.TrimStart('/'));
            if (e == null) return null;
            using var s = e.Open();
            return XDocument.Load(s);
        }
        public byte[]? Bytes(string part)
        {
            var e = Zip.GetEntry(part.TrimStart('/'));
            if (e == null) return null;
            using var s = e.Open(); using var ms = new MemoryStream();
            s.CopyTo(ms); return ms.ToArray();
        }
        /// <summary>Relationships of a part: id → (absolute target part, type).</summary>
        public Dictionary<string, (string target, string type)> Rels(string part)
        {
            var dir = Path.GetDirectoryName(part.TrimStart('/'))?.Replace('\\', '/') ?? "";
            var relsPath = (dir.Length > 0 ? dir + "/" : "") + "_rels/" + Path.GetFileName(part) + ".rels";
            var d = new Dictionary<string, (string, string)>();
            var doc = Xml(relsPath);
            if (doc == null) return d;
            foreach (var rel in doc.Descendants(PKG + "Relationship"))
            {
                var id = (string?)rel.Attribute("Id") ?? "";
                var target = (string?)rel.Attribute("Target") ?? "";
                var type = (string?)rel.Attribute("Type") ?? "";
                if (((string?)rel.Attribute("TargetMode")) == "External") { d[id] = (target, type); continue; }
                d[id] = (Resolve(dir, target), type);
            }
            return d;
        }
        static string Resolve(string dir, string target)
        {
            if (target.StartsWith("/")) return target.TrimStart('/');
            var parts = new List<string>(dir.Length > 0 ? dir.Split('/') : Array.Empty<string>());
            foreach (var seg in target.Split('/'))
            {
                if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (seg != "." && seg.Length > 0) parts.Add(seg);
            }
            return string.Join("/", parts);
        }
        public string? DataUri(string part, long maxBytes = 8_000_000)
        {
            var bytes = Bytes(part);
            if (bytes == null || bytes.Length > maxBytes) return null;
            var ext = Path.GetExtension(part).ToLowerInvariant();
            var mime = ext switch
            {
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp",
                ".svg" => "image/svg+xml", ".webp" => "image/webp", ".tif" or ".tiff" => "image/tiff", _ => null
            };
            return mime == null ? null : $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        public void Dispose() => Zip.Dispose();
    }

    // ================================================================= DOCX
    public static string DocxToHtml(string path)
    {
        using var pkg = new Pkg(path);
        var doc = pkg.Xml("word/document.xml") ?? throw new InvalidDataException("word/document.xml missing");
        var rels = pkg.Rels("word/document.xml");
        var numbering = LoadNumbering(pkg);
        var body = doc.Root!.Element(W + "body")!;
        var sb = new StringBuilder();
        DocxBlocks(body.Elements(), sb, pkg, rels, numbering);
        return Wrap(sb.ToString());
    }

    /// numId → ilvl → ordered?
    static Dictionary<string, Dictionary<int, bool>> LoadNumbering(Pkg pkg)
    {
        var result = new Dictionary<string, Dictionary<int, bool>>();
        var num = pkg.Xml("word/numbering.xml");
        if (num == null) return result;
        var abstracts = new Dictionary<string, Dictionary<int, bool>>();
        foreach (var an in num.Root!.Elements(W + "abstractNum"))
        {
            var levels = new Dictionary<int, bool>();
            foreach (var lvl in an.Elements(W + "lvl"))
            {
                int ilvl = int.TryParse((string?)lvl.Attribute(W + "ilvl"), out var l) ? l : 0;
                var fmt = (string?)lvl.Element(W + "numFmt")?.Attribute(W + "val") ?? "bullet";
                levels[ilvl] = fmt != "bullet" && fmt != "none";
            }
            abstracts[(string?)an.Attribute(W + "abstractNumId") ?? ""] = levels;
        }
        foreach (var n in num.Root.Elements(W + "num"))
        {
            var id = (string?)n.Attribute(W + "numId") ?? "";
            var aid = (string?)n.Element(W + "abstractNumId")?.Attribute(W + "val") ?? "";
            if (abstracts.TryGetValue(aid, out var lv)) result[id] = lv;
        }
        return result;
    }

    static void DocxBlocks(IEnumerable<XElement> blocks, StringBuilder sb, Pkg pkg, Dictionary<string, (string, string)> rels, Dictionary<string, Dictionary<int, bool>> numbering)
    {
        var listStack = new List<(bool ordered, int level)>();
        void CloseLists(int toLevel)
        {
            while (listStack.Count > toLevel) { sb.Append(listStack[^1].ordered ? "</ol>" : "</ul>"); listStack.RemoveAt(listStack.Count - 1); }
        }
        foreach (var el in blocks)
        {
            if (el.Name == W + "sdt") { DocxBlocks(el.Element(W + "sdtContent")?.Elements() ?? Enumerable.Empty<XElement>(), sb, pkg, rels, numbering); continue; }
            if (el.Name == W + "tbl")
            {
                CloseLists(0);
                sb.Append("<table>");
                foreach (var tr in el.Elements(W + "tr"))
                {
                    sb.Append("<tr>");
                    foreach (var tc in tr.Elements(W + "tc"))
                    {
                        var span = (string?)tc.Element(W + "tcPr")?.Element(W + "gridSpan")?.Attribute(W + "val");
                        sb.Append("<td").Append(SpanAttr(span)).Append('>');
                        var inner = new StringBuilder();
                        DocxBlocks(tc.Elements(), inner, pkg, rels, numbering);
                        sb.Append(inner);
                        sb.Append("</td>");
                    }
                    sb.Append("</tr>");
                }
                sb.Append("</table>");
                continue;
            }
            if (el.Name != W + "p") continue;
            var pPr = el.Element(W + "pPr");
            var style = (string?)pPr?.Element(W + "pStyle")?.Attribute(W + "val") ?? "";
            var numPr = pPr?.Element(W + "numPr");
            var inner2 = new StringBuilder();
            DocxRuns(el, inner2, pkg, rels);
            var content = inner2.ToString();
            if (numPr != null)
            {
                var numId = (string?)numPr.Element(W + "numId")?.Attribute(W + "val") ?? "";
                int ilvl = int.TryParse((string?)numPr.Element(W + "ilvl")?.Attribute(W + "val"), out var l) ? l : 0;
                bool ordered = numbering.TryGetValue(numId, out var lv) && lv.TryGetValue(ilvl, out var o) && o;
                if (numId == "0") { CloseLists(0); sb.Append("<p>").Append(content).Append("</p>"); continue; }
                CloseLists(ilvl + 1);
                while (listStack.Count < ilvl + 1) { sb.Append(ordered ? "<ol>" : "<ul>"); listStack.Add((ordered, listStack.Count)); }
                sb.Append("<li>").Append(content).Append("</li>");
                continue;
            }
            CloseLists(0);
            var align = (string?)pPr?.Element(W + "jc")?.Attribute(W + "val");
            var css = align switch { "center" => " style='text-align:center'", "right" or "end" => " style='text-align:right'", "both" => " style='text-align:justify'", _ => "" };
            var lower = style.ToLowerInvariant();
            string tag = lower switch
            {
                "title" => "h1", "subtitle" => "h3",
                _ when lower.StartsWith("heading") && int.TryParse(lower.Replace("heading", ""), out var h) && h is >= 1 and <= 6 => "h" + h,
                _ => "p"
            };
            if (content.Length == 0) content = "&nbsp;";
            sb.Append('<').Append(tag).Append(css).Append('>').Append(content).Append("</").Append(tag).Append('>');
        }
        CloseLists(0);
    }

    static void DocxRuns(XElement container, StringBuilder sb, Pkg pkg, Dictionary<string, (string target, string type)> rels)
    {
        foreach (var node in container.Elements())
        {
            if (node.Name == W + "r") DocxRun(node, sb, pkg, rels);
            else if (node.Name == W + "hyperlink")
            {
                var rid = (string?)node.Attribute(R + "id");
                var href = rid != null && rels.TryGetValue(rid, out var t) ? t.target : "#" + ((string?)node.Attribute(W + "anchor") ?? "");
                sb.Append("<a href='").Append(Html.Escape(href)).Append("'>");
                DocxRuns(node, sb, pkg, rels);
                sb.Append("</a>");
            }
            else if (node.Name == W + "ins" || node.Name == W + "smartTag" || node.Name == W + "sdt" || node.Name == W + "sdtContent" || node.Name == W + "fldSimple")
                DocxRuns(node.Name == W + "sdt" ? node.Element(W + "sdtContent") ?? node : node, sb, pkg, rels);
        }
    }

    static void DocxRun(XElement r, StringBuilder sb, Pkg pkg, Dictionary<string, (string target, string type)> rels)
    {
        var rPr = r.Element(W + "rPr");
        var open = new StringBuilder(); var close = new StringBuilder();
        if (rPr != null)
        {
            bool On(string name) { var e = rPr.Element(W + name); return e != null && ((string?)e.Attribute(W + "val")) is not ("0" or "false"); }
            var style = new StringBuilder();
            if (On("b")) style.Append("font-weight:bold;");
            if (On("i")) style.Append("font-style:italic;");
            if (rPr.Element(W + "u") != null && ((string?)rPr.Element(W + "u")!.Attribute(W + "val")) != "none") style.Append("text-decoration:underline;");
            if (On("strike") || On("dstrike")) style.Append("text-decoration:line-through;");
            var color = (string?)rPr.Element(W + "color")?.Attribute(W + "val");
            if (color != null && color != "auto" && SafeColor("#" + color) is { Length: > 0 } cc) style.Append("color:").Append(cc).Append(';');
            var sz = (string?)rPr.Element(W + "sz")?.Attribute(W + "val");
            if (sz != null && double.TryParse(sz, NumberStyles.Any, CultureInfo.InvariantCulture, out var half)) style.Append("font-size:").Append(half / 2).Append("pt;");
            var hl = (string?)rPr.Element(W + "highlight")?.Attribute(W + "val");
            if (hl != "none" && SafeColor(hl) is { Length: > 0 } hc) style.Append("background:").Append(hc).Append(';');
            var va = (string?)rPr.Element(W + "vertAlign")?.Attribute(W + "val");
            if (va == "superscript") { open.Append("<sup>"); close.Insert(0, "</sup>"); }
            else if (va == "subscript") { open.Append("<sub>"); close.Insert(0, "</sub>"); }
            if (style.Length > 0) { open.Append("<span style='").Append(style).Append("'>"); close.Insert(0, "</span>"); }
        }
        var text = new StringBuilder();
        foreach (var child in r.Elements())
        {
            if (child.Name == W + "t") text.Append(Html.Escape(child.Value));
            else if (child.Name == W + "tab") text.Append("&emsp;");
            else if (child.Name == W + "br") text.Append(((string?)child.Attribute(W + "type")) == "page" ? "<hr style='border:none;border-top:1px dashed #ccc;margin:12px 0'>" : "<br>");
            else if (child.Name == W + "sym") text.Append("&#x").Append((string?)child.Attribute(W + "char") is { } ch && HexChar.IsMatch(ch) ? ch : "25CF").Append(';');
            else if (child.Name == W + "drawing" || child.Name == W + "pict" || child.Name == W + "object")
            {
                var blip = child.Descendants(A + "blip").FirstOrDefault();
                var rid = (string?)blip?.Attribute(R + "embed") ?? (string?)child.Descendants(V + "imagedata").FirstOrDefault()?.Attribute(R + "id");
                if (rid != null && rels.TryGetValue(rid, out var t))
                {
                    var uri = pkg.DataUri(t.target);
                    if (uri != null)
                    {
                        var extent = child.Descendants().FirstOrDefault(e => e.Name.LocalName == "extent");
                        string size = "";
                        if (extent != null && long.TryParse((string?)extent.Attribute("cx"), out var cx))
                            size = $" style='width:{cx / EmuPerPx:0}px;max-width:100%'";
                        text.Append($"<img src='{uri}'{size}>");
                    }
                }
            }
        }
        if (text.Length == 0) return;
        sb.Append(open).Append(text).Append(close);
    }

    // ================================================================= XLSX
    static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static List<(string name, List<string[]> rows)> XlsxSheets(string path)
    {
        using var pkg = new Pkg(path);
        var wb = pkg.Xml("xl/workbook.xml") ?? throw new InvalidDataException("xl/workbook.xml missing");
        var rels = pkg.Rels("xl/workbook.xml");
        var shared = LoadSharedStrings(pkg);
        var dateStyles = LoadDateStyles(pkg);
        bool date1904 = ((string?)wb.Root!.Element(S + "workbookPr")?.Attribute("date1904")) is "1" or "true";
        var result = new List<(string, List<string[]>)>();
        foreach (var sheet in wb.Root!.Element(S + "sheets")!.Elements(S + "sheet"))
        {
            var name = (string?)sheet.Attribute("name") ?? "Sheet";
            var rid = (string?)sheet.Attribute(R + "id") ?? "";
            if (!rels.TryGetValue(rid, out var t)) continue;
            result.Add((name, ReadSheet(pkg, t.target, shared, dateStyles, date1904)));
        }
        return result;
    }

    static List<string> LoadSharedStrings(Pkg pkg)
    {
        var list = new List<string>();
        var e = pkg.Zip.GetEntry("xl/sharedStrings.xml");
        if (e == null) return list;
        using var s = e.Open();
        using var reader = XmlReader.Create(s, new XmlReaderSettings { IgnoreWhitespace = false });
        var cur = new StringBuilder(); bool inSi = false;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si") { inSi = true; cur.Clear(); }
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t" && inSi) cur.Append(reader.ReadElementContentAsString());
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "si") { list.Add(cur.ToString()); inSi = false; }
        }
        return list;
    }

    static HashSet<int> LoadDateStyles(Pkg pkg)
    {
        var set = new HashSet<int>();
        var st = pkg.Xml("xl/styles.xml");
        if (st == null) return set;
        var custom = new Dictionary<int, string>();
        foreach (var nf in st.Root!.Element(S + "numFmts")?.Elements(S + "numFmt") ?? Enumerable.Empty<XElement>())
            if (int.TryParse((string?)nf.Attribute("numFmtId"), out var id)) custom[id] = (string?)nf.Attribute("formatCode") ?? "";
        int idx = 0;
        foreach (var xf in st.Root.Element(S + "cellXfs")?.Elements(S + "xf") ?? Enumerable.Empty<XElement>())
        {
            int id = int.TryParse((string?)xf.Attribute("numFmtId"), out var n) ? n : 0;
            bool isDate = id is (>= 14 and <= 22) or (>= 27 and <= 36) or (>= 45 and <= 47) or (>= 50 and <= 58);
            if (!isDate && custom.TryGetValue(id, out var code))
            {
                var c = System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]", "").ToLowerInvariant();
                isDate = (c.Contains('y') || c.Contains('d') || c.Contains('h')) && !c.Contains('#') && !c.Contains('0');
            }
            if (isDate) set.Add(idx);
            idx++;
        }
        return set;
    }

    static List<string[]> ReadSheet(Pkg pkg, string part, List<string> shared, HashSet<int> dateStyles, bool date1904)
    {
        var rows = new List<string[]>();
        var e = pkg.Zip.GetEntry(part);
        if (e == null) return rows;
        using var s = e.Open();
        using var reader = XmlReader.Create(s);
        List<string>? row = null; int rowIndex = 0;
        string? cellType = null, cellRef = null; int cellStyle = 0;
        string? v = null, inline = null;
        bool advance = true;
        while (!advance || reader.Read())
        {
            advance = true;
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "row":
                        int r = int.TryParse(reader.GetAttribute("r"), out var ri) ? ri : rowIndex + 1;
                        if (r > Files.MaxRows) goto done;
                        while (rows.Count < r - 1) rows.Add(Array.Empty<string>());
                        row = new List<string>(); rowIndex = r;
                        break;
                    case "c":
                        cellType = reader.GetAttribute("t"); cellRef = reader.GetAttribute("r");
                        cellStyle = int.TryParse(reader.GetAttribute("s"), out var si) ? si : 0;
                        v = null; inline = null;
                        if (reader.IsEmptyElement) AddCell(row, cellRef, "");
                        break;
                    case "v": v = reader.ReadElementContentAsString(); advance = false; break;
                    case "t": if (cellType == "inlineStr") { inline = (inline ?? "") + reader.ReadElementContentAsString(); advance = false; } break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "c")
                {
                    string text = cellType switch
                    {
                        "s" => int.TryParse(v, out var si2) && si2 < shared.Count ? shared[si2] : "",
                        "inlineStr" => inline ?? "",
                        "b" => v == "1" ? "TRUE" : "FALSE",
                        "str" or "e" => v ?? "",
                        _ => FormatNumber(v, dateStyles.Contains(cellStyle), date1904),
                    };
                    AddCell(row, cellRef, text);
                }
                else if (reader.LocalName == "row" && row != null) { rows.Add(row.ToArray()); row = null; }
            }
        }
    done:
        while (rows.Count > 0 && rows[^1].All(string.IsNullOrEmpty)) rows.RemoveAt(rows.Count - 1);
        int width = rows.Count == 0 ? 0 : rows.Max(r => { int w = r.Length; while (w > 0 && string.IsNullOrEmpty(r[w - 1])) w--; return w; });
        for (int i = 0; i < rows.Count; i++) if (rows[i].Length > width) rows[i] = rows[i].Take(width).ToArray();
        return rows;
    }

    static void AddCell(List<string>? row, string? cellRef, string text)
    {
        if (row == null) return;
        int col = ColumnIndex(cellRef);
        if (col < 0) col = row.Count;
        if (col >= Files.MaxCols) return;
        while (row.Count < col) row.Add("");
        if (row.Count == col) row.Add(text); else row[col] = text;
    }

    public static int ColumnIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return -1;
        int col = 0, i = 0;
        while (i < cellRef.Length && char.IsLetter(cellRef[i])) { col = col * 26 + (char.ToUpperInvariant(cellRef[i]) - 'A' + 1); i++; }
        return col - 1;
    }

    public static string ColumnName(int c)
    {
        var s = ""; c++;
        while (c > 0) { c--; s = (char)('A' + c % 26) + s; c /= 26; }
        return s;
    }

    static string FormatNumber(string? v, bool isDate, bool date1904)
    {
        if (string.IsNullOrEmpty(v)) return "";
        if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return v;
        if (isDate && d >= 0 && d < 2958466)
        {
            var dt = (date1904 ? new DateTime(1904, 1, 1) : new DateTime(1899, 12, 30)).AddDays(d);
            return d % 1 == 0 ? dt.ToString("yyyy-MM-dd") : dt.ToString("yyyy-MM-dd HH:mm");
        }
        return d.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    // ================================================================= PPTX
    sealed class Theme
    {
        public Dictionary<string, string> Colors = new();
        public string Resolve(XElement? colorParent) => SafeColor(ResolveRaw(colorParent));
        string ResolveRaw(XElement? colorParent)
        {
            if (colorParent == null) return "";
            var srgb = colorParent.Element(A + "srgbClr");
            if (srgb != null) return "#" + (string?)srgb.Attribute("val");
            var scheme = colorParent.Element(A + "schemeClr");
            if (scheme != null)
            {
                var name = (string?)scheme.Attribute("val") ?? "";
                name = name switch { "tx1" => "dk1", "bg1" => "lt1", "tx2" => "dk2", "bg2" => "lt2", _ => name };
                if (Colors.TryGetValue(name, out var c))
                {
                    var lumMod = (string?)scheme.Element(A + "lumMod")?.Attribute("val");
                    var lumOff = (string?)scheme.Element(A + "lumOff")?.Attribute("val");
                    return Adjust(c, lumMod, lumOff);
                }
            }
            var sys = colorParent.Element(A + "sysClr");
            if (sys != null) return "#" + ((string?)sys.Attribute("lastClr") ?? "000000");
            var prst = colorParent.Element(A + "prstClr");
            if (prst != null) return (string?)prst.Attribute("val") ?? "";
            return "";
        }
        static string Adjust(string hex, string? lumMod, string? lumOff)
        {
            if (lumMod == null && lumOff == null) return hex;
            try
            {
                var c = ColorTranslator.FromHtml(hex);
                double mod = lumMod != null ? int.Parse(lumMod) / 100000.0 : 1, off = lumOff != null ? int.Parse(lumOff) / 100000.0 : 0;
                // HSL luminance tweak
                double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
                double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                double l = (max + min) / 2, s = 0, h = 0, d = max - min;
                if (d != 0)
                {
                    s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
                    if (max == r) h = (g - b) / d + (g < b ? 6 : 0); else if (max == g) h = (b - r) / d + 2; else h = (r - g) / d + 4;
                    h /= 6;
                }
                l = Math.Clamp(l * mod + off, 0, 1);
                double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
                double Hue(double t) { if (t < 0) t += 1; if (t > 1) t -= 1; if (t < 1.0 / 6) return p + (q - p) * 6 * t; if (t < 0.5) return q; if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6; return p; }
                int R2 = (int)Math.Round(Hue(h + 1.0 / 3) * 255), G2 = (int)Math.Round(Hue(h) * 255), B2 = (int)Math.Round(Hue(h - 1.0 / 3) * 255);
                return $"#{R2:x2}{G2:x2}{B2:x2}";
            }
            catch { return hex; }
        }
    }

    sealed class SlideCtx
    {
        public Pkg Pkg = null!;
        public Dictionary<string, (string target, string type)> Rels = new();
        public Theme Theme = new();
        public Dictionary<string, XElement> LayoutPh = new();   // key: type|idx
        public Dictionary<string, XElement> MasterPh = new();
    }

    public static (string html, double width, double height) PptxToHtml(string path, string scriptNonce)
    {
        using var pkg = new Pkg(path);
        var pres = pkg.Xml("ppt/presentation.xml") ?? throw new InvalidDataException("ppt/presentation.xml missing");
        var presRels = pkg.Rels("ppt/presentation.xml");
        var sz = pres.Root!.Element(P + "sldSz");
        double W = (long.TryParse((string?)sz?.Attribute("cx"), out var cx) ? cx : 9144000) / EmuPerPx;
        double H = (long.TryParse((string?)sz?.Attribute("cy"), out var cy) ? cy : 6858000) / EmuPerPx;
        var slides = new List<string>();
        var themeCache = new Dictionary<string, Theme>();
        foreach (var sid in pres.Root.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? Enumerable.Empty<XElement>())
        {
            var rid = (string?)sid.Attribute(R + "id") ?? "";
            if (!presRels.TryGetValue(rid, out var t)) continue;
            var slide = pkg.Xml(t.target);
            if (slide == null) continue;
            var ctx = new SlideCtx { Pkg = pkg, Rels = pkg.Rels(t.target) };
            // layout + master placeholders, theme
            var layoutRel = ctx.Rels.Values.FirstOrDefault(r => r.type.EndsWith("/slideLayout"));
            XDocument? layout = layoutRel.target != null ? pkg.Xml(layoutRel.target) : null;
            if (layout != null)
            {
                ctx.LayoutPh = Placeholders(layout);
                var lrels = pkg.Rels(layoutRel.target);
                var masterRel = lrels.Values.FirstOrDefault(r => r.type.EndsWith("/slideMaster"));
                if (masterRel.target != null)
                {
                    var master = pkg.Xml(masterRel.target);
                    if (master != null) ctx.MasterPh = Placeholders(master);
                    var mrels = pkg.Rels(masterRel.target);
                    var themeRel = mrels.Values.FirstOrDefault(r => r.type.EndsWith("/theme"));
                    if (themeRel.target != null)
                    {
                        if (!themeCache.TryGetValue(themeRel.target, out var th)) { th = LoadTheme(pkg, themeRel.target); themeCache[themeRel.target] = th; }
                        ctx.Theme = th;
                    }
                }
            }
            var cSld = slide.Root!.Element(P + "cSld")!;
            string bg = "#fff";
            var bgFill = cSld.Element(P + "bg")?.Element(P + "bgPr")?.Element(A + "solidFill");
            if (bgFill != null) { var c = ctx.Theme.Resolve(bgFill); if (c.Length > 0) bg = c; }
            var parts = new StringBuilder();
            foreach (var shape in cSld.Element(P + "spTree")!.Elements())
                ShapeHtml(shape, parts, ctx, null);
            slides.Add($"<div class='slide' style='width:{W:0.#}px;height:{H:0.#}px;background:{bg}'>{parts}</div>");
        }
        return (SlidesPage(slides, W, H, scriptNonce), W, H);
    }

    static Theme LoadTheme(Pkg pkg, string part)
    {
        var th = new Theme();
        var doc = pkg.Xml(part);
        var scheme = doc?.Root?.Element(A + "themeElements")?.Element(A + "clrScheme");
        if (scheme == null) return th;
        foreach (var el in scheme.Elements())
        {
            var srgb = el.Element(A + "srgbClr");
            var sys = el.Element(A + "sysClr");
            var val = srgb != null ? (string?)srgb.Attribute("val") : (string?)sys?.Attribute("lastClr");
            if (val != null) th.Colors[el.Name.LocalName] = "#" + val;
        }
        return th;
    }

    static Dictionary<string, XElement> Placeholders(XDocument doc)
    {
        var d = new Dictionary<string, XElement>();
        foreach (var sp in doc.Descendants(P + "sp"))
        {
            var ph = sp.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph");
            if (ph == null) continue;
            var type = (string?)ph.Attribute("type") ?? "body";
            var idx = (string?)ph.Attribute("idx") ?? "";
            d.TryAdd(type + "|" + idx, sp);
            d.TryAdd(type + "|", sp);
            if (idx.Length > 0) d.TryAdd("|" + idx, sp);
        }
        return d;
    }

    sealed record Xfrm(double X, double Y, double W, double H, double Rot, bool FlipH, bool FlipV);

    static Xfrm? ReadXfrm(XElement? xfrm)
    {
        if (xfrm == null) return null;
        var off = xfrm.Element(A + "off"); var ext = xfrm.Element(A + "ext");
        if (off == null || ext == null) return null;
        double x = long.Parse((string?)off.Attribute("x") ?? "0") / EmuPerPx, y = long.Parse((string?)off.Attribute("y") ?? "0") / EmuPerPx;
        double w = long.Parse((string?)ext.Attribute("cx") ?? "0") / EmuPerPx, h = long.Parse((string?)ext.Attribute("cy") ?? "0") / EmuPerPx;
        double rot = long.TryParse((string?)xfrm.Attribute("rot"), out var r) ? r / 60000.0 : 0;
        return new Xfrm(x, y, w, h, rot, (string?)xfrm.Attribute("flipH") == "1", (string?)xfrm.Attribute("flipV") == "1");
    }

    sealed record GroupTx(double OffX, double OffY, double ScaleX, double ScaleY, double ChOffX, double ChOffY);

    static Xfrm Apply(Xfrm x, GroupTx? g) => g == null ? x :
        new Xfrm(g.OffX + (x.X - g.ChOffX) * g.ScaleX, g.OffY + (x.Y - g.ChOffY) * g.ScaleY, x.W * g.ScaleX, x.H * g.ScaleY, x.Rot, x.FlipH, x.FlipV);

    static void ShapeHtml(XElement shape, StringBuilder sb, SlideCtx ctx, GroupTx? group)
    {
        var name = shape.Name.LocalName;
        if (name == "grpSp")
        {
            var gx = ReadXfrm(shape.Element(P + "grpSpPr")?.Element(A + "xfrm"));
            GroupTx? tx = group;
            var xf = shape.Element(P + "grpSpPr")?.Element(A + "xfrm");
            if (gx != null && xf != null)
            {
                var chOff = xf.Element(A + "chOff"); var chExt = xf.Element(A + "chExt");
                double cox = chOff != null ? long.Parse((string?)chOff.Attribute("x") ?? "0") / EmuPerPx : 0;
                double coy = chOff != null ? long.Parse((string?)chOff.Attribute("y") ?? "0") / EmuPerPx : 0;
                double cex = chExt != null ? long.Parse((string?)chExt.Attribute("cx") ?? "0") / EmuPerPx : gx.W;
                double cey = chExt != null ? long.Parse((string?)chExt.Attribute("cy") ?? "0") / EmuPerPx : gx.H;
                var outer = Apply(gx, group);
                tx = new GroupTx(outer.X, outer.Y, cex > 0 ? outer.W / cex : 1, cey > 0 ? outer.H / cey : 1, cox, coy);
            }
            foreach (var child in shape.Elements()) ShapeHtml(child, sb, ctx, tx);
            return;
        }
        if (name is not ("sp" or "pic" or "graphicFrame" or "cxnSp")) return;

        var spPr = shape.Element(P + "spPr");
        var xfrm = ReadXfrm(spPr?.Element(A + "xfrm") ?? shape.Element(P + "xfrm"));
        var ph = shape.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph");
        string phType = (string?)ph?.Attribute("type") ?? (ph != null ? "body" : "");
        if (xfrm == null && ph != null)
        {
            var idx = (string?)ph.Attribute("idx") ?? "";
            foreach (var key in new[] { phType + "|" + idx, phType + "|", "|" + idx })
            {
                if (ctx.LayoutPh.TryGetValue(key, out var l)) { xfrm = ReadXfrm(l.Element(P + "spPr")?.Element(A + "xfrm")); if (xfrm != null) break; }
                if (ctx.MasterPh.TryGetValue(key, out var m)) { xfrm = ReadXfrm(m.Element(P + "spPr")?.Element(A + "xfrm")); if (xfrm != null) break; }
            }
        }
        if (xfrm == null) return;
        xfrm = Apply(xfrm, group);
        var style = new StringBuilder($"left:{xfrm.X:0.#}px;top:{xfrm.Y:0.#}px;width:{xfrm.W:0.#}px;height:{xfrm.H:0.#}px;");
        var transforms = new List<string>();
        if (xfrm.Rot != 0) transforms.Add($"rotate({xfrm.Rot:0.#}deg)");
        if (xfrm.FlipH) transforms.Add("scaleX(-1)");
        if (xfrm.FlipV) transforms.Add("scaleY(-1)");
        if (transforms.Count > 0) style.Append("transform:").Append(string.Join(' ', transforms)).Append(';');

        if (name == "pic")
        {
            var rid = (string?)shape.Element(P + "blipFill")?.Element(A + "blip")?.Attribute(R + "embed");
            if (rid != null && ctx.Rels.TryGetValue(rid, out var t))
            {
                var uri = ctx.Pkg.DataUri(t.target);
                if (uri != null) { sb.Append($"<div class='sh' style='{style}'><img src='{uri}'></div>"); return; }
            }
            sb.Append($"<div class='sh' style='{style}background:#ddd'></div>");
            return;
        }
        if (name == "graphicFrame")
        {
            var tbl = shape.Descendants(A + "tbl").FirstOrDefault();
            if (tbl != null)
            {
                var rows = new StringBuilder();
                foreach (var tr in tbl.Elements(A + "tr"))
                {
                    rows.Append("<tr>");
                    foreach (var tc in tr.Elements(A + "tc"))
                    {
                        var span = (string?)tc.Attribute("gridSpan");
                        var fill = ctx.Theme.Resolve(tc.Element(A + "tcPr")?.Element(A + "solidFill"));
                        rows.Append("<td").Append(SpanAttr(span)).Append(fill.Length > 0 ? $" style='background:{fill}'" : "").Append('>');
                        rows.Append(TextBodyHtml(tc.Element(A + "txBody"), ctx, 14, false, "flex-start"));
                        rows.Append("</td>");
                    }
                    rows.Append("</tr>");
                }
                sb.Append($"<div class='sh' style='{style}'><table>{rows}</table></div>");
            }
            else
            {
                var kind = shape.Descendants().Any(e => e.Name.LocalName == "chart") ? "Chart" : shape.Descendants().Any(e => e.Name.LocalName == "relIds") ? "SmartArt" : "Object";
                sb.Append($"<div class='sh' style='{style}background:#f2f2f2;border:1px dashed #aaa;display:flex;align-items:center;justify-content:center;color:#888;font-size:14pt'>{kind}</div>");
            }
            return;
        }
        // sp / cxnSp: fill, line, geometry, text
        bool hasVisual = false;
        var solid = spPr?.Element(A + "solidFill");
        if (solid != null) { var c = ctx.Theme.Resolve(solid); if (c.Length > 0) { style.Append("background:").Append(c).Append(';'); hasVisual = true; } }
        else if (spPr?.Element(A + "gradFill") != null)
        {
            var stops = spPr.Element(A + "gradFill")!.Element(A + "gsLst")?.Elements(A + "gs").Select(gs => ctx.Theme.Resolve(gs)).Where(c => c.Length > 0).ToList();
            if (stops is { Count: > 1 }) { style.Append($"background:linear-gradient(180deg,{string.Join(",", stops)});"); hasVisual = true; }
        }
        else if (spPr?.Element(A + "noFill") == null && ph == null && shape.Element(P + "style")?.Element(A + "fillRef") is { } fillRef && ((string?)fillRef.Attribute("idx")) is not (null or "0"))
        {
            var c = ctx.Theme.Resolve(fillRef);
            if (c.Length > 0) { style.Append("background:").Append(c).Append(';'); hasVisual = true; }
        }
        var ln = spPr?.Element(A + "ln");
        if (ln != null && ln.Element(A + "noFill") == null)
        {
            var c = ctx.Theme.Resolve(ln.Element(A + "solidFill"));
            if (c.Length == 0 && shape.Element(P + "style")?.Element(A + "lnRef") is { } lnRef) c = ctx.Theme.Resolve(lnRef);
            if (c.Length > 0)
            {
                double w = long.TryParse((string?)ln.Attribute("w"), out var lw) ? lw / 12700.0 : 0.75;
                if (name == "cxnSp" || xfrm.H < 2) style.Append($"border-top:{Math.Max(w, 0.75):0.##}pt solid {c};");
                else style.Append($"border:{Math.Max(w, 0.75):0.##}pt solid {c};");
                hasVisual = true;
            }
        }
        var prst = (string?)spPr?.Element(A + "prstGeom")?.Attribute("prst");
        if (prst == "ellipse") style.Append("border-radius:50%;");
        else if (prst == "roundRect") style.Append("border-radius:10px;");

        string inner = "";
        var txBody = shape.Element(P + "txBody");
        if (txBody != null)
        {
            bool isTitle = phType is "title" or "ctrTitle";
            bool isBody = phType is "body" or "subTitle" or "obj";
            double defaultPt = isTitle ? 40 : phType == "subTitle" ? 24 : 18;
            var anchor = (string?)txBody.Element(A + "bodyPr")?.Attribute("anchor") switch { "ctr" => "center", "b" => "flex-end", _ => "flex-start" };
            if (isTitle && txBody.Element(A + "bodyPr")?.Attribute("anchor") == null) anchor = "center";
            inner = TextBodyHtml(txBody, ctx, defaultPt, isBody && phType != "subTitle", anchor);
        }
        if (inner.Length == 0 && !hasVisual) return;
        sb.Append($"<div class='sh' style='{style}'>{inner}</div>");
    }

    static string TextBodyHtml(XElement? txBody, SlideCtx ctx, double defaultPt, bool bullets, string anchor)
    {
        if (txBody == null) return "";
        var sb = new StringBuilder();
        bool any = false;
        foreach (var p in txBody.Elements(A + "p"))
        {
            var pPr = p.Element(A + "pPr");
            var align = (string?)pPr?.Attribute("algn") switch { "ctr" => "center", "r" => "right", "just" => "justify", _ => "left" };
            int lvl = int.TryParse((string?)pPr?.Attribute("lvl"), out var l) ? l : 0;
            bool bullet = bullets ? pPr?.Element(A + "buNone") == null : pPr?.Element(A + "buChar") != null || pPr?.Element(A + "buAutoNum") != null;
            string buChar = (string?)pPr?.Element(A + "buChar")?.Attribute("char") ?? "•";
            double pt = defaultPt - (bullets ? lvl * 2 : 0);
            var runs = new StringBuilder();
            foreach (var node in p.Elements())
            {
                if (node.Name == A + "br") { runs.Append("<br>"); continue; }
                if (node.Name != A + "r" && node.Name != A + "fld") continue;
                var rPr = node.Element(A + "rPr");
                var css = new StringBuilder();
                double size = pt;
                if (rPr != null)
                {
                    if (double.TryParse((string?)rPr.Attribute("sz"), out var sz)) size = sz / 100.0;
                    if ((string?)rPr.Attribute("b") == "1") css.Append("font-weight:bold;");
                    if ((string?)rPr.Attribute("i") == "1") css.Append("font-style:italic;");
                    var u = (string?)rPr.Attribute("u"); if (u != null && u != "none") css.Append("text-decoration:underline;");
                    var c = ctx.Theme.Resolve(rPr.Element(A + "solidFill")); if (c.Length > 0) css.Append("color:").Append(c).Append(';');
                    var face = (string?)rPr.Element(A + "latin")?.Attribute("typeface"); if (face != null && FontName.IsMatch(face)) css.Append("font-family:'").Append(face).Append("',Calibri,sans-serif;");
                }
                css.Insert(0, $"font-size:{size:0.#}pt;");
                var text = node.Element(A + "t")?.Value ?? "";
                runs.Append("<span style='").Append(css).Append("'>").Append(Html.Escape(text)).Append("</span>");
                any = true;
            }
            if (runs.Length == 0) runs.Append($"<span style='font-size:{pt:0.#}pt'>&nbsp;</span>");
            var prefix = bullet && runs.ToString().Contains("</span>") && !runs.ToString().Contains("&nbsp;</span>") ? $"<span style='font-size:{pt:0.#}pt;margin-right:.4em'>{Html.Escape(buChar)}</span>" : "";
            sb.Append($"<p style='text-align:{align};padding-left:{lvl * 18}px;line-height:1.2;margin-bottom:4px'>{prefix}{runs}</p>");
        }
        if (!any && sb.Length == 0) return "";
        return $"<div style='display:flex;flex-direction:column;justify-content:{anchor};height:100%;padding:5px 7px;box-sizing:border-box'>{sb}</div>";
    }

    static string SlidesPage(List<string> slides, double W, double H, string nonce) => $@"<!doctype html><html><head><meta charset='utf-8'><style>
html,body{{margin:0;height:100%;background:#3a3a3a;overflow:hidden;font-family:Calibri,'Segoe UI',Arial,sans-serif}}
#stage{{position:absolute;left:0;top:0;transform-origin:0 0}}
.slide{{position:relative;display:none;overflow:hidden;box-shadow:0 2px 14px rgba(0,0,0,.5)}}
.slide.on{{display:block}}
.sh{{position:absolute;box-sizing:border-box;overflow:hidden}}
.sh p{{margin:0;white-space:pre-wrap;word-wrap:break-word}}
.sh img{{width:100%;height:100%;object-fit:fill;display:block}}
.sh table{{border-collapse:collapse;width:100%;height:100%}}
.sh td{{border:1px solid #999;padding:2px 6px;vertical-align:top;font-size:14pt}}
</style></head><body><div id='stage'>{string.Concat(slides)}</div>
<script nonce='{nonce}'>
var cur=0,N={slides.Count},W={W:0.#},H={H:0.#};
function fit(){{var s=Math.min(innerWidth/(W+40),innerHeight/(H+40));var st=document.getElementById('stage');
 st.style.transform='translate('+((innerWidth-W*s)/2)+'px,'+((innerHeight-H*s)/2)+'px) scale('+s+')';}}
function glanceGo(i){{if(i<0||i>=N)return cur;var sl=document.querySelectorAll('.slide');sl[cur].classList.remove('on');cur=i;sl[cur].classList.add('on');return cur;}}
addEventListener('resize',fit);fit();if(N>0)glanceGo(0);
</script></body></html>";
}
