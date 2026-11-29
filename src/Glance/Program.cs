using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace Glance;

static class Program
{
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glance");
    public static readonly string LogPath = Path.Combine(DataDir, "glance.log");
    const string MutexName = @"Local\GlanceQuickPreviewMutex";
    const string PipeName = "GlanceQuickPreviewIPC";

    [STAThread]
    static void Main(string[] args)
    {
        Directory.CreateDirectory(DataDir);
        string? arg = args.Length > 0 && (File.Exists(args[0]) || Directory.Exists(args[0])) ? Path.GetFullPath(args[0]) : null;
        if (args.Contains("--quit")) { QuitRunning(); return; }
        var mutex = new Mutex(false, MutexName, out bool createdNew);
        if (!createdNew)
        {
            if (arg != null) Forward(arg);
            return;
        }
        GC.KeepAlive(mutex);
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log("unhandled: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("fatal: " + e.ExceptionObject);
        Application.Run(new TrayContext(arg));
    }

    /// <summary>Stop the running instance and wait until it is gone (the installer relies on this).</summary>
    static void QuitRunning()
    {
        if (!Mutex.TryOpenExisting(MutexName, out var running)) return;
        running.Dispose();
        Forward("--quit");
        for (int i = 0; i < 50 && Mutex.TryOpenExisting(MutexName, out var m); i++) { m.Dispose(); Thread.Sleep(100); }
    }

    public static void Log(string msg)
    {
        try { File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss} {msg}\n"); } catch { }
    }

    static void Forward(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch { }
    }

    /// <summary>Listens for `glance.exe &lt;file&gt;` from a second process and previews it in this one.</summary>
    public static void StartIpcServer(Action<string> onMessage)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1);
                    server.WaitForConnection();
                    using var ms = new MemoryStream();
                    server.CopyTo(ms);
                    var text = Encoding.UTF8.GetString(ms.ToArray()).Trim();
                    if (text.Length > 0) onMessage(text);
                }
                catch (Exception e) { Log("ipc: " + e.Message); Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "GlanceIPC" };
        thread.Start();
    }
}

/// <summary>Tray icon + keyboard hook + preview window. Lives for the whole session.</summary>
sealed class TrayContext : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly NotifyIcon _tray;
    readonly PreviewForm _form;
    readonly KeyboardHook _hook;
    readonly ToolStripMenuItem _startup;
    readonly SynchronizationContext _ui;

    public TrayContext(string? initialFile)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _form = new PreviewForm(Path.Combine(Program.DataDir, "cache"), Program.Log);
        _form.CreateControl();   // create the handle now so BeginInvoke / hook callbacks work
        _ = _form.Handle;

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Glance: select a file in Explorer and press Space") { Enabled = false });
        menu.Items.Add("Preview selected file now", null, (_, _) => PreviewNow());
        menu.Items.Add("Close preview", null, (_, _) => _form.HidePreview());
        menu.Items.Add(new ToolStripSeparator());
        _startup = new ToolStripMenuItem("Run at startup") { CheckOnClick = true, Checked = IsStartupEnabled() };
        _startup.CheckedChanged += (_, _) => SetStartup(_startup.Checked);
        menu.Items.Add(_startup);
        menu.Items.Add("Open log folder", null, (_, _) => System.Diagnostics.Process.Start("explorer.exe", Program.DataDir));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit Glance", null, (_, _) => Quit());
        _tray = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath), Text = "Glance — select a file in Explorer and press Space",
            ContextMenuStrip = menu, Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) PreviewNow(); };

        _hook = new KeyboardHook
        {
            Marshal = _form,
            ShouldSwallow = () => ExplorerSelection.ForegroundFilePane(Program.Log) != null,   // cheap: no COM here
            Triggered = OnSpace,
        };

        Program.StartIpcServer(msg => _ui.Post(_ =>
        {
            if (msg == "--quit") Quit();
            else _form.ShowPreview(false, Native.GetForegroundWindow(), new[] { msg });
        }, null));

        // Pre-warm the WebView2 runtime so the first HTML/Office preview is instant.
        var warm = new System.Windows.Forms.Timer { Interval = 2000 };
        warm.Tick += (_, _) => { warm.Stop(); _ = _form.WarmWebView(); };
        warm.Start();

        if (initialFile != null) _form.ShowPreview(false, Native.GetForegroundWindow(), new[] { initialFile });
    }

    void OnSpace()
    {
        try
        {
            if (_form.Shown) { _form.HidePreview(); return; }
            var pane = ExplorerSelection.ForegroundFilePane();
            if (pane == null) { Program.Log("  (no file pane on dispatch)"); return; }
            var (desktop, hwnd) = pane.Value;
            var paths = ExplorerSelection.SelectedPaths(desktop, hwnd, Program.Log);
            Program.Log($"  selection: [{string.Join(", ", paths.Take(3))}]");
            if (paths.Count > 0) _form.ShowPreview(desktop, hwnd, paths);
        }
        catch (Exception e) { Program.Log("space: " + e); }
    }

    void PreviewNow()
    {
        try
        {
            // whatever is selected in any Explorer window, else on the desktop
            var fg = Native.GetForegroundWindow();
            var cls = Native.ClassName(fg);
            if (ExplorerSelection.IsExplorerFrame(cls) || ExplorerSelection.IsDesktop(cls))
            {
                var paths = ExplorerSelection.SelectedPaths(ExplorerSelection.IsDesktop(cls), fg, Program.Log);
                if (paths.Count > 0) { _form.ShowPreview(ExplorerSelection.IsDesktop(cls), fg, paths); return; }
            }
            var dp = ExplorerSelection.SelectedPaths(true, IntPtr.Zero, Program.Log);
            if (dp.Count > 0) _form.ShowPreview(true, fg, dp);
        }
        catch (Exception e) { Program.Log("preview now: " + e); }
    }

    static bool IsStartupEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("Glance") is string;
    }

    static void SetStartup(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue("Glance", $"\"{Application.ExecutablePath}\"");
            else k.DeleteValue("Glance", false);
        }
        catch (Exception e) { Program.Log("startup toggle: " + e.Message); }
    }

    void Quit()
    {
        _form.HidePreview(restoreFocus: false);
        _hook.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        ExitThread();
    }
}
