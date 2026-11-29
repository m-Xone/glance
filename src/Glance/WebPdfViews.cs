using System.Drawing.Drawing2D;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Glance;

// ================================================================= WebView2: HTML, SVG, Markdown, docx, pptx
internal sealed class WebView : Panel, IViewer
{
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White, TabStop = false };
    readonly string _cacheDir;
    Task? _init;
    Action? _pending;
    int _pages = 1, _page;

    public Control Control => this;
    public int Pages => _pages; public int Page => _page;
    public string Meta { get; private set; } = "";
    public Size? Natural { get; private set; }
    public string? Shape { get; private set; }
    public string PageLabel => $"{_page + 1} / {_pages}";
    public string SelectedText => "";
    public event Action? PageChanged;
    /// <summary>Keys the page forwarded to us (Escape, Space, Enter, ArrowLeft/Right, Home, End).</summary>
    public event Action<string>? KeyFromPage;
    public bool Ready => _init is { IsCompletedSuccessfully: true };

    public WebView(string cacheDir)
    {
        _cacheDir = cacheDir; TabStop = false;
        Controls.Add(_web);
    }

    public Task Warm() => _init ??= Init();

    async Task Init()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_cacheDir, "WebView2"));
        await _web.EnsureCoreWebView2Async(env);
        var cw = _web.CoreWebView2;
        cw.Settings.AreDevToolsEnabled = false;
        cw.Settings.IsStatusBarEnabled = false;
        cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
        cw.Settings.IsZoomControlEnabled = true;
        cw.Settings.AreDefaultContextMenusEnabled = true;
        cw.NewWindowRequested += (_, e) => { e.Handled = true; try { cw.Navigate(e.Uri); } catch { } };
        cw.WebMessageReceived += (_, e) => { try { KeyFromPage?.Invoke(e.TryGetWebMessageAsString()); } catch { } };
        cw.NavigationCompleted += (_, _) => { if (Visible) _web.Focus(); };
        await cw.AddScriptToExecuteOnDocumentCreatedAsync(@"
document.addEventListener('keydown', function(e){
  if (e.ctrlKey || e.altKey || e.metaKey) return;
  var k = e.key;
  if (k === 'Escape' || k === ' ' || k === 'Enter' || k === 'ArrowLeft' || k === 'ArrowRight') {
    var t = e.target && e.target.tagName; if (t === 'INPUT' || t === 'TEXTAREA' || (e.target && e.target.isContentEditable)) return;
    window.chrome.webview.postMessage(k); e.preventDefault();
  }
}, true);");
        cw.NavigateToString("<html><body style='background:#fff'></body></html>");
        var p = _pending; _pending = null; p?.Invoke();
    }

    public void Load(string path)
    {
        _pages = 1; _page = 0; Natural = null; Shape = null;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var dir = Path.GetDirectoryName(path) ?? "";
        Action nav;
        switch (ext)
        {
            case ".md": case ".markdown": case ".mdown": case ".mkd": case ".mkdn":
            {
                var (text, _) = Files.ReadText(path);
                var html = Office.Wrap(Markdown.ToHtml(text), "md");
                nav = () => NavigateHtml(html, dir);
                Meta = "Markdown";
                break;
            }
            case ".docx": case ".docm": case ".dotx": case ".dotm":
            {
                var html = Office.DocxToHtml(path);
                nav = () => NavigateHtml(html, dir);
                Natural = new Size(1224, 1584);
                Meta = "Word document";
                break;
            }
            case ".pptx": case ".pptm": case ".potx": case ".potm":
            {
                var nonce = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
                var (html, w, h) = Office.PptxToHtml(path, nonce);
                _pages = Math.Max(1, CountOccurrences(html, "<div class='slide'"));
                Natural = new Size((int)(w * 1.6), (int)(h * 1.6));
                nav = () => NavigateHtml(html, dir, nonce);
                Meta = $"{_pages} slide{(_pages != 1 ? "s" : "")}";
                break;
            }
            case ".svg":
            {
                var uri = AttrUri(path);
                var html = "<html><body style='margin:0;height:100vh;display:flex;align-items:center;justify-content:center;background:#e9e9e9'>" +
                           $"<img src='{uri}' style='max-width:96vw;max-height:96vh'></body></html>";
                nav = () => NavigateHtml(html, dir);
                Meta = "SVG";
                break;
            }
            default:
                nav = () => _web.CoreWebView2.Navigate(new Uri(path).AbsoluteUri);
                Meta = "HTML";
                break;
        }
        if (Ready) nav(); else { _pending = nav; _ = Warm(); }
        PageChanged?.Invoke();
    }

    static int CountOccurrences(string s, string sub)
    {
        int n = 0, i = 0;
        while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; }
        return n;
    }

    /// <summary>file:// URI safe inside a quoted attribute (Uri leaves apostrophes unescaped).</summary>
    static string AttrUri(string path) => Html.Escape(new Uri(path).AbsoluteUri.Replace("'", "%27"));

    /// <summary>Show HTML we generated from a document. A CSP blocks every script except our own (by nonce),
    /// so even a converter bug can't let document content run code.</summary>
    void NavigateHtml(string html, string baseDir, string? scriptNonce = null)
    {
        // Always go through a file so relative images resolve and there is no 2 MB NavigateToString limit.
        var script = scriptNonce != null ? $"'nonce-{scriptNonce}'" : "'none'";
        var prefix = "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data: file: https: http:; " +
                     $"style-src 'unsafe-inline'; script-src {script}; form-action 'none'\">" +
                     $"<base href='{AttrUri(baseDir.TrimEnd('\\', '/') + "\\")}'>";
        int head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
        html = head >= 0 ? html.Insert(head + 6, prefix) : prefix + html;
        Directory.CreateDirectory(_cacheDir);
        var file = Path.Combine(_cacheDir, "preview.html");
        File.WriteAllText(file, html);
        _web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri + "?t=" + Environment.TickCount64);
    }

    public void Unload()
    {
        _pending = null;
        if (Ready) _web.CoreWebView2.NavigateToString("<html><body style='background:#fff'></body></html>");
        _pages = 1; _page = 0;
    }

    public void Go(int page)
    {
        if (!Ready) return;
        if (_pages > 1)
        {
            _page = Math.Clamp(page, 0, _pages - 1);
            _ = _web.CoreWebView2.ExecuteScriptAsync($"glanceGo({_page})");
            PageChanged?.Invoke();
        }
        else _ = _web.CoreWebView2.ExecuteScriptAsync(page <= 0 ? "window.scrollTo(0,0)" : "window.scrollTo(0,document.body.scrollHeight)");
    }

    public void Scroll(int dx, int dy) { if (Ready) _ = _web.CoreWebView2.ExecuteScriptAsync($"window.scrollBy({dx},{dy})"); }
    public void ScrollPage(int direction) => Scroll(0, direction * Math.Max(100, Height - 60));
}

// ================================================================= PDF via Windows.Data.Pdf
internal sealed class PdfView : Control, IViewer
{
    const int Margin = 18, Gap = 14;
    readonly VScrollBar _bar = new() { Dock = DockStyle.Right, Width = 17 };
    Windows.Data.Pdf.PdfDocument? _doc;
    FileStream? _stream;
    readonly List<SizeF> _pageSizes = new();      // points
    readonly List<int> _tops = new();
    readonly List<Size> _sizes = new();
    readonly Dictionary<int, Bitmap> _rendered = new();
    readonly HashSet<int> _inFlight = new();
    double _scale = 1; int _cur; int _generation;
    readonly SemaphoreSlim _renderGate = new(2);

    public Control Control => this;
    public int Pages => Math.Max(1, _tops.Count);
    public int Page => _cur;
    public string Meta { get; private set; } = "";
    public Size? Natural { get; private set; }
    public string? Shape => null;
    public string PageLabel => $"{_cur + 1} / {Pages}";
    public string SelectedText => "";
    public event Action? PageChanged;

    public PdfView()
    {
        DoubleBuffered = true; BackColor = Color.FromArgb(0x52, 0x56, 0x59); TabStop = false;
        SetStyle(ControlStyles.ResizeRedraw, true);
        Controls.Add(_bar);
        _bar.ValueChanged += (_, _) => { RenderVisible(); Invalidate(); };
        _bar.TabStop = false;
    }

    public void Load(string path)
    {
        Unload();
        _stream = File.OpenRead(path);
        var fs = _stream;
        _doc = Task.Run(async () => await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(fs.AsRandomAccessStream())).GetAwaiter().GetResult();
        int n = (int)_doc.PageCount;
        for (uint i = 0; i < n; i++)
        {
            using var p = _doc.GetPage(i);
            _pageSizes.Add(new SizeF((float)p.Size.Width, (float)p.Size.Height));
        }
        Meta = $"{n} page{(n != 1 ? "s" : "")}";
        if (n > 0) Natural = new Size((int)(_pageSizes[0].Width * 2), (int)(_pageSizes[0].Height * 2));
        _cur = 0;
        Relayout();
        _bar.Value = 0;
    }

    public void Unload()
    {
        _generation++;
        foreach (var b in _rendered.Values) b.Dispose();
        _rendered.Clear(); _inFlight.Clear(); _pageSizes.Clear(); _tops.Clear(); _sizes.Clear();
        _doc = null;
        _stream?.Dispose(); _stream = null;
        Invalidate();
    }

    int ViewWidth => ClientSize.Width - _bar.Width;

    void Relayout()
    {
        if (_doc == null || _pageSizes.Count == 0) return;
        int keep = _cur;
        double avail = Math.Max(100, ViewWidth - 2 * Margin);
        double widest = _pageSizes.Max(s => s.Width);
        _scale = Math.Clamp(avail / widest, 0.2, 4.0);
        _tops.Clear(); _sizes.Clear();
        int y = Margin;
        foreach (var s in _pageSizes)
        {
            var sz = new Size((int)(s.Width * _scale), (int)(s.Height * _scale));
            _tops.Add(y); _sizes.Add(sz); y += sz.Height + Gap;
        }
        foreach (var b in _rendered.Values) b.Dispose();
        _rendered.Clear(); _inFlight.Clear(); _generation++;
        int total = y + Margin;
        _bar.Minimum = 0; _bar.Maximum = Math.Max(0, total - 1); _bar.LargeChange = Math.Max(1, ClientSize.Height); _bar.SmallChange = 60;
        _bar.Value = Math.Clamp(keep < _tops.Count ? _tops[keep] - Margin : 0, 0, Math.Max(0, _bar.Maximum - _bar.LargeChange + 1));
        RenderVisible();
        Invalidate();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Scroll(0, -e.Delta / 120 * 120);
    }

    void RenderVisible()
    {
        if (_doc == null) return;
        int top = _bar.Value, bottom = top + ClientSize.Height;
        float dpi = DeviceDpi / 96f;
        for (int i = 0; i < _tops.Count; i++)
        {
            int y = _tops[i], h = _sizes[i].Height;
            bool visible = y + h >= top - 400 && y <= bottom + 400;
            if (visible && !_rendered.ContainsKey(i) && _inFlight.Add(i)) QueueRender(i, dpi, _generation);
            else if (!visible && _rendered.TryGetValue(i, out var bmp) && (y + h < top - 3000 || y > bottom + 3000)) { bmp.Dispose(); _rendered.Remove(i); }
        }
        double probe = top + ClientSize.Height / 3.0;
        int cur = 0;
        for (int i = 0; i < _tops.Count; i++) if (_tops[i] - Gap <= probe) cur = i;
        if (cur != _cur) _cur = cur;
        PageChanged?.Invoke();
    }

    void QueueRender(int index, float dpi, int generation)
    {
        var doc = _doc!; var size = _sizes[index];
        int pw = (int)(size.Width * dpi), ph = (int)(size.Height * dpi);
        _ = Task.Run(async () =>
        {
            await _renderGate.WaitAsync();
            try
            {
                if (generation != _generation) return;
                using var page = doc.GetPage((uint)index);
                using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ms, new Windows.Data.Pdf.PdfPageRenderOptions
                {
                    DestinationWidth = (uint)pw, DestinationHeight = (uint)ph, BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
                });
                ms.Seek(0);
                using var net = ms.AsStreamForRead();
                using var tmp = new MemoryStream(); net.CopyTo(tmp); tmp.Position = 0;
                var bmp = new Bitmap(tmp);
                if (IsHandleCreated) BeginInvoke(() =>
                {
                    _inFlight.Remove(index);
                    if (generation != _generation) { bmp.Dispose(); return; }
                    _rendered[index] = bmp; Invalidate();
                });
                else bmp.Dispose();
            }
            catch { if (IsHandleCreated) BeginInvoke(() => _inFlight.Remove(index)); }
            finally { _renderGate.Release(); }
        });
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_doc == null) return;
        int top = _bar.Value; int vw = ViewWidth;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        for (int i = 0; i < _tops.Count; i++)
        {
            int y = _tops[i] - top; var sz = _sizes[i];
            if (y + sz.Height < 0 || y > ClientSize.Height) continue;
            var rect = new Rectangle((vw - sz.Width) / 2, y, sz.Width, sz.Height);
            if (_rendered.TryGetValue(i, out var bmp)) e.Graphics.DrawImage(bmp, rect);
            else e.Graphics.FillRectangle(Brushes.White, rect);
        }
    }

    public void Go(int page)
    {
        if (_tops.Count == 0) return;
        page = Math.Clamp(page, 0, _tops.Count - 1);
        _bar.Value = Math.Clamp(_tops[page] - Margin, 0, Math.Max(0, _bar.Maximum - _bar.LargeChange + 1));
    }
    public void Scroll(int dx, int dy) => _bar.Value = Math.Clamp(_bar.Value + dy, 0, Math.Max(0, _bar.Maximum - _bar.LargeChange + 1));
    public void ScrollPage(int direction) => Scroll(0, direction * Math.Max(100, ClientSize.Height - 60));
}
