using System.Text;

namespace Glance;

/// <summary>Lightweight syntax highlighter: tokenises comments / strings / numbers / keywords and emits HTML or RTF.</summary>
internal static class Highlighter
{
    public enum Kind { Plain, Comment, String, Number, Keyword, Tag, Attr, Preproc }

    sealed class Lang
    {
        public string[] LineComments = Array.Empty<string>();
        public (string open, string close)[] BlockComments = Array.Empty<(string, string)>();
        public string[] StringDelims = { "\"", "'" };
        public string[] TripleDelims = Array.Empty<string>();
        public HashSet<string> Keywords = new();
        public bool Markup;
        public bool Preproc;
        public bool CaseInsensitive;
    }

    static readonly string CKeywords = "abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile while yield let function undefined typeof instanceof export import from of extends implements super package boolean number any never unknown type declare readonly constructor get set fn pub mut impl trait use mod match loop crate self Self where dyn move ref unsafe union func go chan defer select range map fallthrough struct interface package auto register signed unsigned typedef inline restrict template typename friend nullptr constexpr noexcept static_cast dynamic_cast reinterpret_cast const_cast final override int8_t int16_t int32_t int64_t uint8_t uint16_t uint32_t uint64_t size_t val fun when object data sealed companion lateinit vararg";
    static readonly string PyKeywords = "False None True and as assert async await break class continue def del elif else except finally for from global if import in is lambda nonlocal not or pass raise return try while with yield self print len range str int float list dict set tuple bool type object super isinstance";
    static readonly string ShKeywords = "if then else elif fi for while do done case esac in function return exit export local readonly echo set unset shift break continue source alias cd ls rm cp mv mkdir cat grep sed awk sudo param begin process end foreach switch try catch finally throw function filter class enum using module import Write-Host Write-Output Get-ChildItem Set-Location Get-Content Set-Content New-Item Remove-Item Invoke-Expression rem goto call setlocal endlocal errorlevel not exist defined";
    static readonly string SqlKeywords = "select from where insert into values update delete create table drop alter index view join inner left right outer on group by order having limit offset as and or not null is in exists between like distinct union all case when then else end primary key foreign references default unique check constraint begin commit rollback transaction with recursive count sum avg min max cast int integer varchar text date datetime boolean";
    static readonly string LuaKeywords = "and break do else elseif end false for function goto if in local nil not or repeat return then true until while";
    static readonly string RubyKeywords = "alias and begin break case class def defined? do else elsif end ensure false for if in module next nil not or redo rescue retry return self super then true undef unless until when while yield require puts attr_accessor";

    static Lang For(string ext)
    {
        ext = ext.TrimStart('.').ToLowerInvariant();
        switch (ext)
        {
            case "py": case "pyw": case "pyi":
                return new Lang { LineComments = new[] { "#" }, TripleDelims = new[] { "\"\"\"", "'''" }, Keywords = Words(PyKeywords) };
            case "sh": case "bash": case "zsh": case "fish": case "ps1": case "psm1": case "psd1": case "bat": case "cmd": case "makefile": case "mk": case "cmake":
                return new Lang { LineComments = ext is "bat" or "cmd" ? new[] { "rem ", "REM ", "::" } : new[] { "#" }, BlockComments = ext.StartsWith("ps") ? new[] { ("<#", "#>") } : Array.Empty<(string, string)>(), Keywords = Words(ShKeywords), CaseInsensitive = true };
            case "sql":
                return new Lang { LineComments = new[] { "--" }, BlockComments = new[] { ("/*", "*/") }, Keywords = Words(SqlKeywords), CaseInsensitive = true };
            case "lua":
                return new Lang { LineComments = new[] { "--" }, BlockComments = new[] { ("--[[", "]]") }, Keywords = Words(LuaKeywords) };
            case "rb": case "gemfile": case "rake":
                return new Lang { LineComments = new[] { "#" }, Keywords = Words(RubyKeywords) };
            case "ini": case "cfg": case "conf": case "toml": case "yaml": case "yml": case "properties": case "gitignore": case "editorconfig": case "env": case "reg": case "inf":
                return new Lang { LineComments = new[] { "#", ";" }, Keywords = Words("true false null yes no on off") };
            case "json": case "jsonc": case "json5":
                return new Lang { LineComments = new[] { "//" }, BlockComments = new[] { ("/*", "*/") }, Keywords = Words("true false null") };
            case "xml": case "html": case "htm": case "xhtml": case "svg": case "xaml": case "csproj": case "vcxproj": case "props": case "targets": case "plist": case "manifest": case "resx": case "vue": case "svelte": case "wxs":
                return new Lang { Markup = true, BlockComments = new[] { ("<!--", "-->") } };
            case "css": case "scss": case "less":
                return new Lang { LineComments = new[] { "//" }, BlockComments = new[] { ("/*", "*/") }, Keywords = Words("important inherit initial none auto flex grid block inline absolute relative fixed") };
            case "tex": case "latex":
                return new Lang { LineComments = new[] { "%" }, Keywords = new() };
            case "diff": case "patch":
                return new Lang { LineComments = new[] { "-", "+", "@@" }, Keywords = new() };
            case "c": case "h": case "cpp": case "cc": case "cxx": case "hpp": case "hh": case "m": case "mm": case "glsl": case "hlsl": case "wgsl": case "cu":
                return new Lang { LineComments = new[] { "//" }, BlockComments = new[] { ("/*", "*/") }, Keywords = Words(CKeywords), Preproc = true };
            default:
                return new Lang { LineComments = new[] { "//" }, BlockComments = new[] { ("/*", "*/") }, StringDelims = new[] { "\"", "'", "`" }, Keywords = Words(CKeywords) };
        }
    }

    static HashSet<string> Words(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    public static bool Supports(string ext) => !string.IsNullOrEmpty(ext) && ext.ToLowerInvariant() is not (".txt" or ".text" or ".log" or ".nfo" or ".md" or ".markdown" or ".rst" or ".adoc" or ".org" or ".srt" or ".vtt" or ".sub" or ".csv" or ".tsv");

    public static List<(Kind kind, string text)> Tokenize(string src, string ext)
    {
        var lang = For(ext);
        var tokens = new List<(Kind, string)>();
        int i = 0, n = src.Length;
        var plain = new StringBuilder();
        void Flush() { if (plain.Length > 0) { tokens.Add((Kind.Plain, plain.ToString())); plain.Clear(); } }

        while (i < n)
        {
            char c = src[i];
            bool atLineStart = i == 0 || src[i - 1] == '\n';
            // block comments
            bool matched = false;
            foreach (var (open, close) in lang.BlockComments)
            {
                if (string.CompareOrdinal(src, i, open, 0, open.Length) == 0)
                {
                    int end = src.IndexOf(close, i + open.Length, StringComparison.Ordinal);
                    end = end < 0 ? n : end + close.Length;
                    Flush(); tokens.Add((Kind.Comment, src[i..end])); i = end; matched = true; break;
                }
            }
            if (matched) continue;
            foreach (var lc in lang.LineComments)
            {
                bool ok = string.CompareOrdinal(src, i, lc, 0, lc.Length) == 0;
                if (ok && lc.Length == 1 && (lc == "-" || lc == "+") && !atLineStart) ok = false;
                if (ok && lc == "#" && ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase) == false && i + 1 < n && src[i + 1] == '!' && !atLineStart) ok = false;
                if (ok)
                {
                    int end = src.IndexOf('\n', i); end = end < 0 ? n : end;
                    Flush(); tokens.Add((Kind.Comment, src[i..end])); i = end; matched = true; break;
                }
            }
            if (matched) continue;
            if (lang.Markup)
            {
                if (c == '<' && i + 1 < n && (char.IsLetter(src[i + 1]) || src[i + 1] == '/' || src[i + 1] == '?' || src[i + 1] == '!'))
                {
                    int end = src.IndexOf('>', i); end = end < 0 ? n : end + 1;
                    Flush();
                    TokenizeTag(src[i..end], tokens);
                    i = end; continue;
                }
                plain.Append(c); i++; continue;
            }
            // preprocessor
            if (lang.Preproc && c == '#' && atLineStart)
            {
                int end = src.IndexOf('\n', i); end = end < 0 ? n : end;
                Flush(); tokens.Add((Kind.Preproc, src[i..end])); i = end; continue;
            }
            // strings
            foreach (var td in lang.TripleDelims)
            {
                if (string.CompareOrdinal(src, i, td, 0, td.Length) == 0)
                {
                    int end = src.IndexOf(td, i + td.Length, StringComparison.Ordinal);
                    end = end < 0 ? n : end + td.Length;
                    Flush(); tokens.Add((Kind.String, src[i..end])); i = end; matched = true; break;
                }
            }
            if (matched) continue;
            foreach (var sd in lang.StringDelims)
            {
                if (c == sd[0])
                {
                    int j = i + 1;
                    while (j < n && src[j] != sd[0] && src[j] != '\n') { if (src[j] == '\\') j++; j++; }
                    if (j < n && src[j] == sd[0]) j++;
                    // apostrophes inside prose (don't) shouldn't eat a whole line: require closing quote on the same line
                    if (sd == "'" && (j >= n || src[j - 1] != '\'') ) { plain.Append(c); i++; matched = true; break; }
                    Flush(); tokens.Add((Kind.String, src[i..j])); i = j; matched = true; break;
                }
            }
            if (matched) continue;
            // numbers
            if (char.IsDigit(c) && (i == 0 || !char.IsLetterOrDigit(src[i - 1]) && src[i - 1] != '_'))
            {
                int j = i + 1;
                while (j < n && (char.IsLetterOrDigit(src[j]) || src[j] == '.' || src[j] == '_')) j++;
                Flush(); tokens.Add((Kind.Number, src[i..j])); i = j; continue;
            }
            // identifiers / keywords
            if (char.IsLetter(c) || c == '_' || c == '$' || c == '@')
            {
                int j = i + 1;
                while (j < n && (char.IsLetterOrDigit(src[j]) || src[j] == '_' || src[j] == '-' && ext.EndsWith("ps1") || src[j] == '?' && lang.Keywords.Contains("defined?"))) j++;
                var word = src[i..j];
                var key = lang.CaseInsensitive ? word.ToLowerInvariant() : word;
                if (lang.Keywords.Contains(key)) { Flush(); tokens.Add((Kind.Keyword, word)); }
                else plain.Append(word);
                i = j; continue;
            }
            plain.Append(c); i++;
        }
        Flush();
        return tokens;
    }

    static void TokenizeTag(string tag, List<(Kind, string)> tokens)
    {
        // <name attr="value" attr2='v'>
        int i = 0, n = tag.Length;
        var sb = new StringBuilder();
        int nameEnd = 0;
        while (nameEnd < n && !char.IsWhiteSpace(tag[nameEnd]) && tag[nameEnd] != '>' && !(nameEnd > 0 && tag[nameEnd] == '/')) nameEnd++;
        tokens.Add((Kind.Tag, tag[..nameEnd]));
        i = nameEnd;
        while (i < n)
        {
            char c = tag[i];
            if (c == '"' || c == '\'')
            {
                int j = tag.IndexOf(c, i + 1); j = j < 0 ? n : j + 1;
                if (sb.Length > 0) { tokens.Add((Kind.Attr, sb.ToString())); sb.Clear(); }
                tokens.Add((Kind.String, tag[i..j])); i = j; continue;
            }
            if (c == '>' || c == '/' && i == n - 2)
            {
                if (sb.Length > 0) { tokens.Add((Kind.Attr, sb.ToString())); sb.Clear(); }
                tokens.Add((Kind.Tag, tag[i..])); return;
            }
            sb.Append(c); i++;
        }
        if (sb.Length > 0) tokens.Add((Kind.Attr, sb.ToString()));
    }

    static readonly Dictionary<Kind, Color> Colors = new()
    {
        [Kind.Plain] = Color.FromArgb(0x1f, 0x1f, 0x1f),
        [Kind.Comment] = Color.FromArgb(0x3d, 0x7b, 0x3d),
        [Kind.String] = Color.FromArgb(0xa3, 0x15, 0x15),
        [Kind.Number] = Color.FromArgb(0x09, 0x88, 0x5a),
        [Kind.Keyword] = Color.FromArgb(0x00, 0x00, 0xcc),
        [Kind.Tag] = Color.FromArgb(0x80, 0x00, 0x80),
        [Kind.Attr] = Color.FromArgb(0x1f, 0x1f, 0x1f),
        [Kind.Preproc] = Color.FromArgb(0x7a, 0x3e, 0x9d),
    };

    public static string ToHtml(string src, string extOrLang)
    {
        if (string.IsNullOrEmpty(extOrLang)) return Html.Escape(src);
        var ext = extOrLang.StartsWith('.') ? extOrLang : "." + LangToExt(extOrLang);
        var sb = new StringBuilder();
        foreach (var (kind, text) in Tokenize(src, ext))
        {
            if (kind == Kind.Plain) sb.Append(Html.Escape(text));
            else
            {
                var c = Colors[kind];
                sb.Append($"<span style='color:#{c.R:x2}{c.G:x2}{c.B:x2}{(kind == Kind.Keyword ? ";font-weight:600" : "")}'>").Append(Html.Escape(text)).Append("</span>");
            }
        }
        return sb.ToString();
    }

    static string LangToExt(string lang) => lang.ToLowerInvariant() switch
    {
        "python" => "py", "javascript" => "js", "typescript" => "ts", "csharp" or "c#" => "cs", "c++" => "cpp",
        "shell" or "bash" or "console" => "sh", "powershell" => "ps1", "rust" => "rs", "golang" => "go", "ruby" => "rb",
        "yaml" => "yml", "markup" => "xml", var l => l,
    };

    /// <summary>RTF for a RichTextBox: instant, native, selectable.</summary>
    public static string ToRtf(string src, string ext, string fontName, float pt, bool highlight)
    {
        var kinds = Enum.GetValues<Kind>();
        var sb = new StringBuilder(src.Length * 2 + 512);
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fmodern\fcharset0 ").Append(fontName).Append(";}}{\\colortbl;");
        foreach (var k in kinds) { var c = Colors[k]; sb.Append($"\\red{c.R}\\green{c.G}\\blue{c.B};"); }
        sb.Append("}\\f0\\fs").Append((int)(pt * 2)).Append("\\pard\\li140\\ri140\\sb80\\cf1 ");
        var tokens = highlight ? Tokenize(src, ext) : new List<(Kind, string)> { (Kind.Plain, src) };
        foreach (var (kind, text) in tokens)
        {
            int idx = Array.IndexOf(kinds, kind) + 1;
            if (kind != Kind.Plain) sb.Append("\\cf").Append(idx).Append(kind == Kind.Keyword ? "\\b " : " ");
            AppendRtfText(sb, text);
            if (kind != Kind.Plain) sb.Append(kind == Kind.Keyword ? "\\b0\\cf1 " : "\\cf1 ");
        }
        sb.Append('}');
        return sb.ToString();
    }

    static void AppendRtfText(StringBuilder sb, string text)
    {
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '{': sb.Append("\\{"); break;
                case '}': sb.Append("\\}"); break;
                case '\n': sb.Append("\\line "); break;
                case '\r': break;
                case '\t': sb.Append("\\tab "); break;
                default:
                    if (ch < 0x80) sb.Append(ch);
                    else sb.Append("\\u").Append((int)(short)ch).Append('?');
                    break;
            }
        }
    }
}
