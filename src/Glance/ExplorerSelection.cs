using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Glance;

/// <summary>
/// What is selected in an Explorer window / on the desktop. Goes through
/// IShellWindows -> IServiceProvider -> IShellBrowser -> active IShellView -> GetItemObject(SVGIO_SELECTION)
/// (the drag-and-drop data object), which is reliable for cloud-sync folders and multiple tabs, unlike
/// the scripting-level Document.SelectedItems.
/// </summary>
internal static class ExplorerSelection
{
    static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    static readonly Guid IID_IDataObject = new("0000010e-0000-0000-C000-000000000046");
    const int SVGIO_SELECTION = 1, SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1, CF_HDROP = 15;

    static object? _shellWindows;

    static IShellWindows ShellWindows()
    {
        if (_shellWindows == null)
            _shellWindows = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellWindows)!)!;
        return (IShellWindows)_shellWindows;
    }

    public static bool IsExplorerFrame(string cls) => cls is "CabinetWClass" or "ExploreWClass";
    public static bool IsDesktop(string cls) => cls is "Progman" or "WorkerW";

    /// <summary>Foreground Explorer/desktop whose *file list* has keyboard focus (not the address bar, search box or a rename edit).</summary>
    public static (bool desktop, IntPtr hwnd)? ForegroundFilePane(Action<string>? log = null)
    {
        var hwnd = Native.GetForegroundWindow();
        var cls = Native.ClassName(hwnd);
        bool desktop = IsDesktop(cls);
        if (!desktop && !IsExplorerFrame(cls)) return null;
        var chain = Native.AncestorClasses(Native.FocusedControl(hwnd));
        var focus = chain.Count > 0 ? chain[0] : "";
        log?.Invoke($"space in {(desktop ? "desktop" : "explorer")}: focus={focus} chain=[{string.Join(",", chain)}]");
        if (focus is "Edit" or "RichEdit20W" or "RichEditD2DPT") return null;
        if (focus is not ("DirectUIHWND" or "SysListView32") && !chain.Contains("SHELLDLL_DefView")) return null;
        return (desktop, hwnd);
    }

    public static List<string> SelectedPaths(bool desktop, IntPtr frame, Action<string>? log = null)
    {
        var result = new List<string>();
        try
        {
            foreach (var w in BrowserEntries(desktop, frame))
            {
                List<string>? paths = null;
                try { paths = ViewSelection(w); }
                catch (Exception e) { log?.Invoke("  view selection failed: " + e.Message); }
                finally { Marshal.FinalReleaseComObject(w); }
                if (paths == null) continue;              // inactive tab
                foreach (var p in paths)
                    if (!string.IsNullOrEmpty(p) && !p.StartsWith("::") && (File.Exists(p) || Directory.Exists(p)))
                        result.Add(p);
                return result;
            }
        }
        catch (Exception e) { log?.Invoke("  selection failed: " + e.Message); _shellWindows = null; }
        return result;
    }

    static IEnumerable<object> BrowserEntries(bool desktop, IntPtr frame)
    {
        var sw = ShellWindows();
        if (desktop)
        {
            object loc = 0, root = null!;
            var w = sw.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
            if (w != null) yield return w;
            yield break;
        }
        int count = sw.Count;
        for (int i = 0; i < count; i++)
        {
            object? w = null;
            try { w = sw.Item(i); } catch { }
            if (w == null) continue;
            long hwnd;
            try { hwnd = Convert.ToInt64(((dynamic)w).HWND); } catch { Marshal.FinalReleaseComObject(w); continue; }
            if (hwnd == (long)frame) yield return w;
            else Marshal.FinalReleaseComObject(w);
        }
    }

    /// <summary>Paths selected in the active view of one browser entry; null if the entry is an inactive tab.</summary>
    static List<string>? ViewSelection(object browser)
    {
        var sp = (IServiceProvider)browser;
        Guid sid = SID_STopLevelBrowser, iid = IID_IShellBrowser;
        if (sp.QueryService(ref sid, ref iid, out var pBrowser) != 0 || pBrowser == IntPtr.Zero) return null;
        var sb = (IShellBrowser)Marshal.GetObjectForIUnknown(pBrowser);
        Marshal.Release(pBrowser);
        try
        {
            if (sb.QueryActiveShellView(out var sv) != 0 || sv == null) return null;
            try
            {
                if (sv.GetWindow(out var viewHwnd) == 0 && viewHwnd != IntPtr.Zero && !Native.IsWindowVisible(viewHwnd)) return null;
                Guid dataIid = IID_IDataObject;
                if (sv.GetItemObject(SVGIO_SELECTION, ref dataIid, out var pData) != 0 || pData == IntPtr.Zero) return new List<string>();
                var dobj = (System.Runtime.InteropServices.ComTypes.IDataObject)Marshal.GetObjectForIUnknown(pData);
                Marshal.Release(pData);
                try { return HDropPaths(dobj); }
                finally { Marshal.FinalReleaseComObject(dobj); }
            }
            finally { Marshal.FinalReleaseComObject(sv); }
        }
        finally { Marshal.FinalReleaseComObject(sb); }
    }

    static List<string> HDropPaths(System.Runtime.InteropServices.ComTypes.IDataObject dobj)
    {
        var fmt = new FORMATETC { cfFormat = CF_HDROP, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        dobj.GetData(ref fmt, out var medium);
        var list = new List<string>();
        try
        {
            var hdrop = medium.unionmember;
            uint n = Native.DragQueryFileW(hdrop, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < n; i++)
            {
                uint len = Native.DragQueryFileW(hdrop, i, null, 0);
                var sb = new StringBuilder((int)len + 1);
                Native.DragQueryFileW(hdrop, i, sb, len + 1);
                list.Add(sb.ToString());
            }
        }
        finally { ReleaseStgMedium(ref medium); }
        return list;
    }

    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    // ---- COM interfaces --------------------------------------------------------------

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    interface IShellWindows
    {
        [DispId(0x60020000)] int Count { get; }
        [DispId(0)][return: MarshalAs(UnmanagedType.IDispatch)] object Item([In, MarshalAs(UnmanagedType.Struct)] object index);
        [DispId(0x60020008)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([In, MarshalAs(UnmanagedType.Struct)] ref object pvarLoc, [In, MarshalAs(UnmanagedType.Struct)] ref object pvarLocRoot,
                            int swClass, out int phwnd, int swfwOptions);
    }

    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        // IOleWindow
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(bool enter);
        // IShellBrowser
        [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
        [PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
        [PreserveSig] int EnableModelessSB(bool enable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        [PreserveSig] int QueryActiveShellView(out IShellView ppshv);
        [PreserveSig] int OnViewWindowActive(IShellView pshv);
        [PreserveSig] int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(bool enter);
        [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
        [PreserveSig] int EnableModeless(bool enable);
        [PreserveSig] int UIActivate(uint state);
        [PreserveSig] int Refresh();
        [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
        [PreserveSig] int DestroyViewWindow();
        [PreserveSig] int GetCurrentInfo(IntPtr pfs);
        [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
        [PreserveSig] int SaveViewState();
        [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
        [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv);
    }
}
