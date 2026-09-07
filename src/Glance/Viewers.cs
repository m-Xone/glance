using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Glance;

/// <summary>Every viewer: Load(path), paging, scrolling, header metadata, preferred window size.</summary>
internal interface IViewer
{
    Control Control { get; }
    void Load(string path);
    void Unload();
    int Pages { get; }
    int Page { get; }
    void Go(int page);
    void Scroll(int dx, int dy);
    void ScrollPage(int direction);
    string Meta { get; }
    Size? Natural { get; }      // content size at its ideal scale, if known
    string? Shape { get; }      // "compact" | "wide" | null
    string PageLabel { get; }
    string SelectedText { get; }
    event Action? PageChanged;
}

internal static class Fonts
{
    public static Font Mono(float pt)
    {
        foreach (var name in new[] { "Cascadia Mono", "Consolas", "Courier New" })
        {
            var f = new Font(name, pt);
            if (f.Name == name) return f;
            f.Dispose();
        }
        return new Font(FontFamily.GenericMonospace, pt);
    }
    public static readonly Font UI = new("Segoe UI", 9.5f);
    public static readonly Font UIBold = new("Segoe UI", 10f, FontStyle.Bold);
}

// ================================================================= images
internal sealed class ImageView : Control, IViewer
{
    Image? _img; bool _animated;
    public Control Control => this;
    public int Pages => 1; public int Page => 0;
    public string Meta { get; private set; } = "";
    public Size? Natural { get; private set; }
    public string? Shape => null;
    public string PageLabel => "";
    public string SelectedText => "";
    public event Action? PageChanged { add { } remove { } }

    public ImageView()
    {
        DoubleBuffered = true; BackColor = Color.FromArgb(0xe9, 0xe9, 0xe9);
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;
    }

    public void Load(string path)
    {
        Unload();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".gif")
        {
            _img = Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
            _animated = ImageAnimator.CanAnimate(_img);
            if (_animated) ImageAnimator.Animate(_img, (_, _) => { if (IsHandleCreated) BeginInvoke(Invalidate); });
            Natural = _img.Size;
            Meta = $"{_img.Width} × {_img.Height}" + (_animated ? "  ·  animated GIF" : "");
        }
        else
        {
            var screen = Screen.FromControl(this).Bounds.Size;
            var (bmp, w, h) = Wic.Decode(path, screen.Width * 2, screen.Height * 2);
            _img = bmp;
            Natural = new Size(w, h);
            Meta = $"{w} × {h}";
        }
        Invalidate();
    }

    public void Unload()
    {
        if (_img != null)
        {
            if (_animated) ImageAnimator.StopAnimate(_img, null);
            _img.Dispose(); _img = null; _animated = false;
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_img == null) return;
        if (_animated) ImageAnimator.UpdateFrames(_img);
        var area = ClientRectangle; area.Inflate(-8, -8);
        double scale = Math.Min(1.0, Math.Min((double)area.Width / _img.Width, (double)area.Height / _img.Height));
        int w = (int)(_img.Width * scale), h = (int)(_img.Height * scale);
        var dest = new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        e.Graphics.DrawImage(_img, dest);
    }

    public void Go(int page) { }
    public void Scroll(int dx, int dy) { }
    public void ScrollPage(int direction) { }
}

/// <summary>Windows Imaging Component via WinRT: PNG/JPEG/BMP/TIFF/ICO/WebP/HEIC…, EXIF orientation respected.</summary>
internal static class Wic
{
    public static (Bitmap bmp, int width, int height) Decode(string path, int maxW, int maxH)
    {
        return Task.Run(async () =>
        {
            using var fs = File.OpenRead(path);
            using var ras = fs.AsRandomAccessStream();
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
            uint w = decoder.OrientedPixelWidth, h = decoder.OrientedPixelHeight;
            var transform = new Windows.Graphics.Imaging.BitmapTransform();
            if (w > maxW || h > maxH)
            {
                double k = Math.Min((double)maxW / w, (double)maxH / h);
                transform.ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * k);
                transform.ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * k);
                transform.InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant;
            }
            var sb = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, transform,
                Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb);
            int pw = sb.PixelWidth, ph = sb.PixelHeight;
            var buffer = new Windows.Storage.Streams.Buffer((uint)(pw * ph * 4));
            sb.CopyToBuffer(buffer);
            var bytes = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(buffer);
            sb.Dispose();
            var bmp = new Bitmap(pw, ph, PixelFormat.Format32bppPArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, pw, ph), ImageLockMode.WriteOnly, bmp.PixelFormat);
            for (int y = 0; y < ph; y++) Marshal.Copy(bytes, y * pw * 4, data.Scan0 + y * data.Stride, pw * 4);
            bmp.UnlockBits(data);
            return (bmp, (int)w, (int)h);
        }).GetAwaiter().GetResult();
    }
}

// ================================================================= text / code
internal sealed class TextView : RichTextBox, IViewer
{
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    const int EM_LINESCROLL = 0xB6;
    readonly Font _mono = Fonts.Mono(10f);
    int _lineHeight = 17;

    public Control Control => this;
    public int Pages => 1; public int Page => 0;
    public string Meta { get; private set; } = "";
    public Size? Natural => null;
    public string? Shape => null;
    public string PageLabel => "";
    public string SelectedText => base.SelectedText;
    public event Action? PageChanged { add { } remove { } }

    public TextView()
    {
        ReadOnly = true; BorderStyle = BorderStyle.None; DetectUrls = false; HideSelection = false;
        BackColor = Color.White; ForeColor = Color.FromArgb(0x1f, 0x1f, 0x1f);
        Font = _mono; ScrollBars = RichTextBoxScrollBars.Both; TabStop = false;
        _lineHeight = TextRenderer.MeasureText("X", _mono).Height;
    }

    public void Load(string path)
    {
        var (text, truncated) = Files.ReadText(path);
        var ext = Path.GetExtension(path);
        bool wrap = ext.ToLowerInvariant() is ".txt" or ".log" or ".text" or "" or ".nfo" or ".rtf";
        WordWrap = wrap;
        bool highlight = Highlighter.Supports(ext) && text.Length < 400_000;
        Rtf = Highlighter.ToRtf(text, ext, _mono.Name, _mono.Size, highlight);
        Select(0, 0);
        int lines = 1; foreach (var c in text) if (c == '\n') lines++;
        Meta = $"{lines:n0} lines" + (truncated ? "  ·  showing first 2 MB" : "");
    }

    [DllImport("user32.dll")] static extern bool HideCaret(IntPtr h);
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); HideCaret(Handle); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); HideCaret(Handle); }
    public void Unload() { Clear(); }
    public void Go(int page) { Select(page <= 0 ? 0 : TextLength, 0); ScrollToCaret(); HideCaret(Handle); }
    public void Scroll(int dx, int dy) => SendMessage(Handle, EM_LINESCROLL, (IntPtr)(dx / 8), (IntPtr)(dy / _lineHeight));
    public void ScrollPage(int direction) => Scroll(0, direction * Math.Max(100, Height - 60));
}

// ================================================================= spreadsheets
internal sealed class SheetView : TabControl, IViewer
{
    List<(string name, List<string[]> rows)> _sheets = new();
    readonly HashSet<int> _filled = new();
    public Control Control => this;
    public int Pages => Math.Max(1, _sheets.Count);
    public int Page => Math.Max(0, SelectedIndex);
    public string Meta { get; private set; } = "";
    public Size? Natural => null;
    public string? Shape => "wide";
    public string PageLabel => _sheets.Count == 0 ? "" : $"{_sheets[Page].name}   ({Page + 1} / {_sheets.Count})";
    public string SelectedText => Grid()?.GetClipboardContent()?.GetText() ?? "";
    public event Action? PageChanged;

    public SheetView()
    {
        Alignment = TabAlignment.Bottom; TabStop = false; Font = Fonts.UI;
        SelectedIndexChanged += (_, _) => { Fill(SelectedIndex); PageChanged?.Invoke(); };
    }

    DataGridView? Grid() => SelectedTab?.Controls.Count > 0 ? SelectedTab.Controls[0] as DataGridView : null;

    public void Load(string path)
    {
        Unload();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        _sheets = ext is ".csv" or ".tsv" ? Files.ReadCsv(path) : Office.XlsxSheets(path);
        foreach (var (name, rows) in _sheets)
        {
            var page = new TabPage(name);
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, VirtualMode = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersWidth = 52, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
                GridColor = Color.FromArgb(0xdf, 0xe3, 0xe8), Font = Fonts.UI, TabStop = false, SelectionMode = DataGridViewSelectionMode.CellSelect,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing, ColumnHeadersHeight = 24,
                EnableHeadersVisualStyles = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None, ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
            };
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(0xf3, 0xf3, 0xf3);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(0x33, 0x33, 0x33);
            grid.RowHeadersDefaultCellStyle.BackColor = Color.FromArgb(0xf3, 0xf3, 0xf3);
            grid.RowHeadersDefaultCellStyle.ForeColor = Color.FromArgb(0x55, 0x55, 0x55);
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(0xf7, 0xf9, 0xfc);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(0xcc, 0xe0, 0xff);
            grid.DefaultCellStyle.SelectionForeColor = Color.Black;
            grid.RowTemplate.Height = 22;
            grid.RowPostPaint += (s, e) =>
            {
                var g = (DataGridView)s!;
                var rect = new Rectangle(e.RowBounds.Left, e.RowBounds.Top, g.RowHeadersWidth - 2, e.RowBounds.Height);
                TextRenderer.DrawText(e.Graphics, (e.RowIndex + 1).ToString(), g.Font, rect, g.RowHeadersDefaultCellStyle.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            };
            page.Controls.Add(grid);
            TabPages.Add(page);
        }
        int n = _sheets.Count, rows0 = n > 0 ? _sheets[0].rows.Count : 0;
        Meta = $"{n} sheet{(n != 1 ? "s" : "")}  ·  {rows0:n0} rows" + (rows0 >= Files.MaxRows ? "+" : "");
        if (n > 0) { SelectedIndex = 0; Fill(0); }
        PageChanged?.Invoke();
    }

    void Fill(int i)
    {
        if (i < 0 || i >= _sheets.Count || !_filled.Add(i)) return;
        var rows = _sheets[i].rows;
        var grid = (DataGridView)TabPages[i].Controls[0];
        int ncols = rows.Count == 0 ? 0 : rows.Max(r => r.Length);
        grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < rows.Count && e.ColumnIndex < rows[e.RowIndex].Length) e.Value = rows[e.RowIndex][e.ColumnIndex];
        };
        grid.CellFormatting += (_, e) =>
        {
            if (e.Value is string s && s.Length > 0 && double.TryParse(s.Replace(",", ""), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double _))
                e.CellStyle!.Alignment = DataGridViewContentAlignment.MiddleRight;
        };
        for (int c = 0; c < ncols; c++)
        {
            int maxLen = 4;
            for (int r = 0; r < Math.Min(rows.Count, 300); r++) if (c < rows[r].Length) maxLen = Math.Max(maxLen, rows[r][c].Length);
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Office.ColumnName(c), Width = Math.Clamp(maxLen * 8 + 16, 60, 420), SortMode = DataGridViewColumnSortMode.NotSortable });
        }
        grid.RowCount = rows.Count;
        if (grid.RowCount > 0) grid.CurrentCell = null;
    }

    public void Unload()
    {
        foreach (TabPage p in TabPages) { foreach (Control c in p.Controls) c.Dispose(); }
        TabPages.Clear(); _sheets = new(); _filled.Clear();
    }

    public void Go(int page) { if (_sheets.Count > 0) SelectedIndex = Math.Clamp(page, 0, _sheets.Count - 1); }
    public void Scroll(int dx, int dy)
    {
        var g = Grid(); if (g == null || g.RowCount == 0) return;
        if (dy != 0) g.FirstDisplayedScrollingRowIndex = Math.Clamp(g.FirstDisplayedScrollingRowIndex + dy / 22, 0, g.RowCount - 1);
        if (dx != 0) g.HorizontalScrollingOffset = Math.Max(0, g.HorizontalScrollingOffset + dx);
    }
    public void ScrollPage(int direction) { var g = Grid(); if (g != null) Scroll(0, direction * Math.Max(1, g.DisplayedRowCount(false)) * 22); }
}

// ================================================================= generic info / folders / archives
internal sealed class InfoView : Panel, IViewer
{
    readonly PictureBox _icon = new() { SizeMode = PictureBoxSizeMode.CenterImage, Height = 272, Dock = DockStyle.Top };
    readonly Label _title = new() { Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 15f, FontStyle.Bold), ForeColor = Color.FromArgb(0x22, 0x22, 0x22), AutoEllipsis = true };
    readonly Label _details = new() { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleCenter, Font = Fonts.UI, ForeColor = Color.FromArgb(0x55, 0x55, 0x55) };
    readonly TextBox _listing = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, Font = Fonts.Mono(9.5f), WordWrap = false, TabStop = false };
    readonly Panel _listingPad = new() { Dock = DockStyle.Fill, Padding = new Padding(40, 12, 40, 24) };

    public Control Control => this;
    public int Pages => 1; public int Page => 0;
    public string Meta { get; private set; } = "";
    public Size? Natural => null;
    public string? Shape => "compact";
    public string PageLabel => "";
    public string SelectedText => _listing.SelectedText;
    public event Action? PageChanged { add { } remove { } }

    public InfoView()
    {
        BackColor = Color.FromArgb(0xfa, 0xfa, 0xfa); TabStop = false;
        _listingPad.Controls.Add(_listing);
        Controls.Add(_listingPad); Controls.Add(_details); Controls.Add(_title); Controls.Add(_icon);
    }

    public void Load(string path)
    {
        Unload();
        _title.Text = Path.GetFileName(path) is { Length: > 0 } n ? n : path;
        _icon.Image = Native.ShellImage(path, 256);
        var mtime = File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm");
        var lines = new StringBuilder();
        if (Directory.Exists(path))
        {
            string[] names;
            try { names = Directory.GetFileSystemEntries(path).Select(Path.GetFileName).Cast<string>().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray(); }
            catch { names = Array.Empty<string>(); }
            _details.Text = $"Folder  ·  {names.Length:n0} items  ·  modified {mtime}";
            Meta = "Folder";
            foreach (var nm in names.Take(400))
            {
                var full = Path.Combine(path, nm);
                if (Directory.Exists(full)) lines.Append("📁 ").Append(nm).AppendLine();
                else { long size = 0; try { size = new FileInfo(full).Length; } catch { } lines.Append("   ").Append(nm.PadRight(60)).Append(' ').Append(Files.HumanSize(size).PadLeft(10)).AppendLine(); }
            }
            if (names.Length > 400) lines.Append($"… and {names.Length - 400:n0} more");
            _listing.Text = lines.ToString(); _listingPad.Visible = true;
            return;
        }
        var kind = Native.TypeName(path);
        long len = new FileInfo(path).Length;
        _details.Text = $"{kind}  ·  {Files.HumanSize(len)}  ·  modified {mtime}";
        Meta = kind;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".zip" or ".jar" or ".whl" or ".nupkg" or ".xpi" or ".cbz" or ".epub" or ".vsix" or ".apk")
        {
            try
            {
                var (entries, total) = Files.ZipListing(path);
                foreach (var (name, size) in entries) lines.Append(name.PadRight(70)).Append(' ').Append(Files.HumanSize(size).PadLeft(10)).AppendLine();
                if (total > entries.Count) lines.Append($"… and {total - entries.Count:n0} more");
                _details.Text += $"  ·  {total:n0} entries";
            }
            catch (Exception e) { lines.Append("(could not read archive: ").Append(e.Message).Append(')'); }
        }
        _listing.Text = lines.ToString();
        _listingPad.Visible = lines.Length > 0;
    }

    public void Unload() { _icon.Image?.Dispose(); _icon.Image = null; _listing.Clear(); }
    public void Go(int page) { }
    public void Scroll(int dx, int dy) { }
    public void ScrollPage(int direction) { }
}
