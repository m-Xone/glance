using Microsoft.Win32;

namespace Glance;

/// <summary>The Quick Look style pop-up: header (name, meta, page nav, Open, ✕) + one viewer.</summary>
internal sealed class PreviewForm : Form
{
    static readonly HashSet<string> ImageExt = new() { ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".heic", ".heif", ".avif", ".jxr", ".dds", ".cur" };
    static readonly HashSet<string> WebExt = new() { ".html", ".htm", ".xhtml", ".svg", ".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".docx", ".docm", ".dotx", ".dotm", ".pptx", ".pptm", ".potx", ".potm" };
    static readonly HashSet<string> SheetExt = new() { ".xlsx", ".xlsm", ".xltx", ".xltm", ".csv", ".tsv" };
    static readonly HashSet<string> ZipExt = new() { ".zip", ".jar", ".whl", ".nupkg", ".xpi", ".cbz", ".epub", ".vsix", ".apk" };
    static readonly HashSet<string> TextNames = new() { "makefile", "dockerfile", "cmakelists.txt", "license", "readme", "changelog", "authors", "todo", "notice" };
    static readonly HashSet<string> TextExt = new(".txt .text .log .ini .cfg .conf .json .jsonc .xml .yaml .yml .toml .py .pyw .c .h .cpp .hpp .cc .hh .cxx .cs .go .rs .js .mjs .cjs .ts .tsx .jsx .java .kt .kts .swift .rb .php .pl .pm .lua .sh .bash .zsh .fish .ps1 .psm1 .psd1 .bat .cmd .sql .r .m .mm .scala .hs .ex .exs .erl .clj .css .scss .less .vue .svelte .zig .nim .dart .glsl .hlsl .wgsl .cu .cmake .mk .gradle .proto .graphql .tex .rst .adoc .org .nfo .diff .patch .gitignore .gitattributes .editorconfig .env .dockerfile .vtt .srt .sub .reg .inf .manifest .csproj .vcxproj .sln .plist .props .targets .resx .xaml .wxs .ipynb .lock .cfg .properties".Split(' '));

    readonly Panel _header = new() { Dock = DockStyle.Top, Height = 46, BackColor = Color.FromArgb(0xf3, 0xf3, 0xf3) };
    readonly PictureBox _fileIcon = new() { Size = new Size(20, 20), SizeMode = PictureBoxSizeMode.Zoom };
    readonly Label _name = new() { AutoSize = true, Font = Fonts.UIBold, ForeColor = Color.FromArgb(0x22, 0x22, 0x22) };
    readonly Label _meta = new() { AutoSize = true, Font = Fonts.UI, ForeColor = Color.FromArgb(0x77, 0x77, 0x77) };
    readonly Button _prev = FlatButton("◀"), _next = FlatButton("▶"), _open = FlatButton("Open ↗"), _close = FlatButton("✕");
    readonly Label _pageLbl = new() { AutoSize = true, Font = Fonts.UI, ForeColor = Color.FromArgb(0x33, 0x33, 0x33) };
    readonly Panel _host = new() { Dock = DockStyle.Fill, BackColor = Color.White };
    readonly Label _error = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(0xa0, 0, 0), Font = new Font("Segoe UI", 11f), Visible = false };

    readonly ImageView _image = new();
    readonly TextView _text = new();
    readonly WebView _webView;
    readonly PdfView _pdf = new();
    readonly SheetView _sheet = new();
    readonly InfoView _info = new();
    IViewer? _viewer;
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 250 };
    readonly Action<string> _log;

    public string? CurrentPath { get; private set; }
    public IntPtr SourceHwnd { get; private set; }
    public bool Shown { get; private set; }
    public bool SourceIsDesktop { get; private set; }

    public PreviewForm(string cacheDir, Action<string> log)
    {
        _log = log;
        _webView = new WebView(cacheDir);
        Text = "Glance"; Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; KeyPreview = true;
        MinimumSize = new Size(640, 460); Size = new Size(1100, 760); BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.Sizable;

        // header layout
        var left = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(10, 0, 0, 0), Margin = Padding.Empty };
        _fileIcon.Margin = new Padding(0, 13, 6, 0); _name.Margin = new Padding(0, 13, 6, 0); _meta.Margin = new Padding(0, 14, 0, 0);
        left.Controls.AddRange(new Control[] { _fileIcon, _name, _meta });
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 0, 6, 0) };
        _open.Margin = new Padding(0, 9, 4, 0); _close.Margin = new Padding(0, 9, 0, 0);
        _open.Width = 82; _close.Width = 36; _close.Font = new Font("Segoe UI", 12f);
        right.Controls.AddRange(new Control[] { _open, _close });
        var center = new FlowLayoutPanel { Anchor = AnchorStyles.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        _prev.Margin = new Padding(0, 9, 2, 0); _next.Margin = new Padding(2, 9, 0, 0); _pageLbl.Margin = new Padding(6, 14, 6, 0);
        _prev.Width = _next.Width = 34;
        center.Controls.AddRange(new Control[] { _prev, _pageLbl, _next });
        _header.Controls.AddRange(new Control[] { center, left, right });
        _header.Resize += (_, _) => center.Left = (_header.Width - center.Width) / 2;
        center.Resize += (_, _) => center.Left = (_header.Width - center.Width) / 2;
        center.Height = 44;

        _prev.Click += (_, _) => StepPage(-1);
        _next.Click += (_, _) => StepPage(1);
        _open.Click += (_, _) => OpenDefault();
        _close.Click += (_, _) => HidePreview();
        _close.MouseEnter += (_, _) => { _close.BackColor = Color.FromArgb(0xe8, 0x11, 0x23); _close.ForeColor = Color.White; };
        _close.MouseLeave += (_, _) => { _close.BackColor = Color.Transparent; _close.ForeColor = Color.FromArgb(0x44, 0x44, 0x44); };

        foreach (var v in new IViewer[] { _image, _text, _webView, _pdf, _sheet, _info })
        {
            v.Control.Dock = DockStyle.Fill; v.Control.Visible = false;
            _host.Controls.Add(v.Control);
            v.PageChanged += UpdatePageUi;
        }
        _host.Controls.Add(_error);
        _host.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Color.FromArgb(0xd9, 0xd9, 0xd9) });   // added last => docked first
        _webView.KeyFromPage += key => HandleKey(key switch
        {
            "Escape" => Keys.Escape, " " => Keys.Space, "Enter" => Keys.Enter, "ArrowLeft" => Keys.Left, "ArrowRight" => Keys.Right, _ => Keys.None
        });
        Controls.Add(_host); Controls.Add(_header);
        _poll.Tick += (_, _) => Poll();
        ApplyDarkTitleBar();
    }

    static Button FlatButton(string text)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, Height = 28, TabStop = false, Font = Fonts.UI, ForeColor = Color.FromArgb(0x33, 0x33, 0x33), BackColor = Color.Transparent, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0; b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xdc, 0xdc, 0xdc);
        return b;
    }

    public Task WarmWebView() => _webView.Warm();

    // ------------------------------------------------------------ dispatch
    IViewer PickViewer(string path)
    {
        if (Directory.Exists(path)) return _info;
        var name = Path.GetFileName(path).ToLowerInvariant();
        var ext = Path.GetExtension(name);
        if (ImageExt.Contains(ext)) return _image;
        if (ext == ".pdf") return _pdf;
        if (WebExt.Contains(ext)) return _webView;
        if (SheetExt.Contains(ext)) return _sheet;
        if (TextExt.Contains(ext) || TextNames.Contains(name) || name.StartsWith('.')) return _text;
        if (ZipExt.Contains(ext)) return _info;
        try { if (new FileInfo(path).Length < 50_000_000 && Files.LooksLikeText(path)) return _text; } catch { }
        return _info;
    }

    public void LoadFile(string path)
    {
        CurrentPath = path;
        var fileName = Path.GetFileName(path) is { Length: > 0 } n ? n : path;
        Text = fileName + " — Glance";
        _name.Text = fileName;
        try { _fileIcon.Image?.Dispose(); _fileIcon.Image = Native.SmallIcon(path); } catch { _fileIcon.Image = null; }
        var old = _viewer;
        var viewer = PickViewer(path);
        _error.Visible = false;
        try { viewer.Load(path); }
        catch (Exception e)
        {
            _log($"load failed for {path}: {e}");
            try { viewer.Unload(); } catch { }
            try
            {
                viewer = _info; viewer.Load(path);
            }
            catch (Exception e2)
            {
                _error.Text = $"Could not preview this file.\n\n{e.Message}\n{e2.Message}";
                _error.Visible = true; _error.BringToFront();
                if (old != null) { old.Control.Visible = false; old.Unload(); }
                _viewer = null; UpdatePageUi(); return;
            }
            _meta.Text = "·  Could not render: " + e.Message;
        }
        if (old != null && old != viewer) { old.Control.Visible = false; old.Unload(); }
        _viewer = viewer;
        viewer.Control.Visible = true; viewer.Control.BringToFront();
        _meta.Text = string.IsNullOrEmpty(viewer.Meta) ? "" : "·  " + viewer.Meta;
        UpdatePageUi();
        FitWindow();
        if (viewer != _webView) viewer.Control.Focus();
    }

    void UpdatePageUi()
    {
        var v = _viewer;
        bool paged = v != null && v.Pages > 1;
        _prev.Visible = _next.Visible = _pageLbl.Visible = paged;
        if (paged)
        {
            _pageLbl.Text = v!.PageLabel;
            _prev.Enabled = v.Page > 0; _next.Enabled = v.Page < v.Pages - 1;
        }
    }

    void StepPage(int d) { if (_viewer is { Pages: > 1 } v) v.Go(v.Page + d); }

    // ------------------------------------------------------------ sizing (window fits the content, Quick Look style)
    Screen SourceScreen()
    {
        if (SourceHwnd != IntPtr.Zero && Native.GetWindowRect(SourceHwnd, out var r))
            return Screen.FromPoint(new Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2));
        return Screen.PrimaryScreen ?? Screen.AllScreens[0];
    }

    Size SizeFor(IViewer v, Size avail)
    {
        int maxW = (int)(avail.Width * 0.86), maxH = (int)(avail.Height * 0.90);
        int minW = 640, minH = 460;
        float dpi = DeviceDpi / 96f;
        int chromeH = (int)(46 * dpi) + 38;
        if (v.Natural is { Width: > 0, Height: > 0 } nat)
        {
            double w = nat.Width * dpi + 40, h = nat.Height * dpi + chromeH + 40;
            double k = Math.Min(1.0, Math.Min(maxW / w, maxH / h));
            return new Size(Math.Max(minW, (int)(w * k)), Math.Max(minH, (int)(h * k)));
        }
        return v.Shape switch
        {
            "compact" => new Size(Math.Min((int)(760 * dpi), maxW), Math.Min((int)(660 * dpi), maxH)),
            "wide" => new Size(Math.Min(maxW, (int)(1400 * dpi)), Math.Min(maxH, (int)(Math.Min(maxW, 1400 * dpi) * 9 / 16) + chromeH)),
            _ => new Size(Math.Min((int)(1150 * dpi), maxW), Math.Min((int)(820 * dpi), maxH)),
        };
    }

    void FitWindow()
    {
        if (_viewer == null) return;
        var area = SourceScreen().WorkingArea;
        var size = SizeFor(_viewer, area.Size);
        Bounds = new Rectangle(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2, size.Width, size.Height);
    }

    // ------------------------------------------------------------ show / hide
    public void ShowPreview(bool desktop, IntPtr sourceHwnd, IList<string> paths)
    {
        if (paths.Count == 0) return;
        SourceHwnd = sourceHwnd; SourceIsDesktop = desktop;
        Shown = true;
        if (!Visible) { Opacity = 0; Show(); }
        try { LoadFile(paths[0]); } catch (Exception e) { _log(e.ToString()); }
        Opacity = 1;
        Activate();
        Native.ForceForeground(Handle);
        _poll.Start();
    }

    public void HidePreview(bool restoreFocus = true)
    {
        if (!Shown) return;
        Shown = false;
        _poll.Stop();
        Hide();
        if (_viewer != null) { try { _viewer.Unload(); } catch { } _viewer.Control.Visible = false; _viewer = null; }
        CurrentPath = null;
        if (restoreFocus && SourceHwnd != IntPtr.Zero && Native.IsWindow(SourceHwnd)) Native.SetForegroundWindow(SourceHwnd);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HidePreview(); }
        else base.OnFormClosing(e);
    }

    void OpenDefault()
    {
        var path = CurrentPath;
        if (path == null) return;
        HidePreview(restoreFocus: false);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) { _log("open failed: " + e.Message); }
    }

    // ------------------------------------------------------------ follow the Explorer selection while open
    void Poll()
    {
        if (!Shown) return;
        var fg = Native.GetForegroundWindow();
        if (fg == Handle) return;
        var cls = Native.ClassName(fg);
        bool desktop = ExplorerSelection.IsDesktop(cls);
        if (desktop || ExplorerSelection.IsExplorerFrame(cls))
        {
            var paths = ExplorerSelection.SelectedPaths(desktop, fg);
            if (paths.Count > 0 && paths[0] != CurrentPath) { SourceHwnd = fg; SourceIsDesktop = desktop; try { LoadFile(paths[0]); } catch (Exception e) { _log(e.ToString()); } }
            return;
        }
        var pn = Native.ProcessName(fg);
        if (pn.Length > 0 && pn != "explorer.exe" && pn != "glance.exe") HidePreview(restoreFocus: false);
    }

    // ------------------------------------------------------------ keys
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (HandleKey(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public bool HandleKey(Keys keyData)
    {
        var key = keyData & Keys.KeyCode; bool ctrl = (keyData & Keys.Control) != 0;
        var v = _viewer;
        switch (key)
        {
            case Keys.Escape: case Keys.Space: HidePreview(); return true;
            case Keys.Enter: OpenDefault(); return true;
            case Keys.O when ctrl: OpenDefault(); return true;
            case Keys.C when ctrl:
                if (v != null && v.SelectedText is { Length: > 0 } t) { Clipboard.SetText(t); return true; }
                return false;
        }
        if (v == null) return false;
        switch (key)
        {
            case Keys.Right: case Keys.Left:
                int d = key == Keys.Right ? 1 : -1;
                if (v.Pages > 1) StepPage(d); else v.Scroll(d * 80, 0);
                return true;
            case Keys.Down: v.Scroll(0, 80); return true;
            case Keys.Up: v.Scroll(0, -80); return true;
            case Keys.PageDown: v.ScrollPage(1); return true;
            case Keys.PageUp: v.ScrollPage(-1); return true;
            case Keys.Home: v.Go(0); return true;
            case Keys.End: v.Go(v.Pages - 1); return true;
        }
        return false;
    }

    void ApplyDarkTitleBar()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            bool dark = k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            int on = dark ? 1 : 0;
            Native.DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        }
        catch { }
    }
}
