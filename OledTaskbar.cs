using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

// The shell has a single auto-hide bit. In extended mode leave it off and
// manage just the Explorer bar that belongs to the built-in panel.
internal sealed class OledTaskbar : IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    struct Rect {
        public int left,top,right,bottom;
        public Rectangle Bounds {get{return Rectangle.FromLTRB(left,top,right,bottom);}}
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Info { public int size; public Rect monitor,work; public int flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct AppBar {public int size;public IntPtr h;public uint message,edge;public Rect bounds;public IntPtr state;}
    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg,ref AppBar data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int length);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h,int flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m,ref Info info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SystemParametersInfo(uint action,uint param,ref Rect r,uint flags);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int command);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    const int Hide=0, ShowNoActivate=8;
    const uint SetWorkArea=0x002f;
    readonly Stopwatch scan = new Stopwatch();
    readonly Stopwatch identity = new Stopwatch();
    Rectangle knownPanel;
    readonly Stopwatch grace = new Stopwatch();
    readonly Timer timer=new Timer();
    IntPtr bar;
    Rectangle panel,strip;
    Rect savedWork,expanded;
    bool hasWork,shown,managedInternal;
    public OledTaskbar() {
        timer.Interval=70;
        timer.Tick+=delegate {
            try {
                Point p;
                if(GetCursorPos(out p)) Poll(p);
                else Reset();
            } catch { Reset(); }
        };
    }
    public void Enable(bool on) {
        timer.Enabled=on;
        if(!on) Reset();
    }
    static bool Monitor(IntPtr h,out Info mi) {
        mi=new Info();mi.size=Marshal.SizeOf(mi);
        var m=MonitorFromWindow(h,0);
        return m!=IntPtr.Zero && GetMonitorInfo(m,ref mi);
    }
    static bool IsBar(IntPtr h) {
        if(h==IntPtr.Zero) return false;
        var s=new StringBuilder(64);
        GetClassName(h,s,s.Capacity);
        return s.ToString()=="Shell_SecondaryTrayWnd" || s.ToString()=="Shell_TrayWnd";
    }
    internal static bool OnEdge(Rectangle screen,Point p) {
        return screen.Contains(p) && p.Y>=screen.Bottom-3;
    }
    internal static bool NativeHide(int count, Rectangle oled) {
        return count==1 && !oled.IsEmpty;
    }
    static bool ConfigureWindows(bool hide) {
        var data=new AppBar();
        data.size=Marshal.SizeOf(data);
        data.h=FindWindowEx(IntPtr.Zero,IntPtr.Zero,"Shell_TrayWnd",null);
        if(data.h==IntPtr.Zero) return false;
        long state=(long)SHAppBarMessage(4,ref data).ToUInt64(); // ABM_GETSTATE
        if(((state&1)!=0)==hide) return true;
        data.state=new IntPtr(hide ? state|1L : state&~1L);
        SHAppBarMessage(10,ref data); // ABM_SETSTATE, allow Explorer to relayout
        return false;
    }
    void Restore() {
        if(IsBar(bar)) {
            Info mi;
            if(hasWork && Monitor(bar,out mi) && mi.monitor.Bounds==panel &&
                mi.work.Bounds==expanded.Bounds)
                SystemParametersInfo(SetWorkArea,0,ref savedWork,0);
            if(!IsWindowVisible(bar)) ShowWindowAsync(bar,ShowNoActivate);
        }
        bar=IntPtr.Zero; panel=strip=Rectangle.Empty;
        hasWork=shown=false;
        grace.Reset();
    }
    public void Reset() {
        Restore();
        identity.Reset();
        scan.Reset();
    }
    void Scan() {
        scan.Restart();
        int count=GetSystemMetrics(80); // SM_CMONITORS
        if(SystemInformation.TerminalServerSession || count!=Screen.AllScreens.Length) {Restore();return;}
        if(!identity.IsRunning || identity.ElapsedMilliseconds>=10000 || knownPanel.IsEmpty) {
            knownPanel=Guard.FindPanel(true);
            identity.Restart();
        }
        Rectangle next=knownPanel;
        if(next!=panel || count<2) Restore();
        if(!next.IsEmpty) managedInternal=true;
        if(!managedInternal) return;
        if(!ConfigureWindows(NativeHide(count,next))) {Restore();return;}
        if(next.IsEmpty || count<2) return;
        foreach(string cls in new[]{"Shell_SecondaryTrayWnd","Shell_TrayWnd"}) {
            IntPtr h=IntPtr.Zero;
            while((h=FindWindowEx(IntPtr.Zero,h,cls,null))!=IntPtr.Zero) {
                Info mi;Rect r;
                if(!Monitor(h,out mi) || mi.monitor.Bounds!=next || !GetWindowRect(h,out r)) continue;
                if(r.bottom!=next.Bottom || r.left!=next.Left || r.right!=next.Right ||
                   r.Bounds.Height<8 || r.Bounds.Height>next.Height/4) continue;
                if(bar!=h || strip!=r.Bounds) {
                    Restore();
                    bar=h;panel=next;strip=r.Bounds;
                    // Recover the original reservation after a forced update of
                    // a previous instance which left this same taskbar hidden.
                    if(!IsWindowVisible(h) && mi.work.bottom==next.Bottom) {
                        savedWork=expanded=mi.work;
                        savedWork.bottom=r.top;
                        hasWork=true;
                    }
                }
                // Expand only the exact reservation made by this taskbar.
                // No registry write, no global WM_SETTINGCHANGE.
                if(mi.work.bottom==r.top) {
                    savedWork=expanded=mi.work;
                    expanded.bottom=next.Bottom;
                    hasWork=SystemParametersInfo(SetWorkArea,0,ref expanded,0);
                }
                return;
            }
        }
        Restore();
    }
    bool KeepOpen(Point p) {
        if(strip.Contains(p)) return true;
        if(!panel.Contains(p)) return false;
        if(GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0) return true;
        var h=GetForegroundWindow();
        Info mi;
        if(h==bar || !Monitor(h,out mi) || mi.monitor.Bounds!=panel) return false;
        var name=new StringBuilder(96);
        GetClassName(h,name,name.Capacity);
        switch(name.ToString()) {
            case "#32768": case "TaskListThumbnailWnd": case "Windows.UI.Core.CoreWindow":
            case "TopLevelWindowForOverflowXamlIsland": case "Xaml_WindowedPopupClass": return true;
            default: return false;
        }
    }
    internal void Poll(Point p) {
        if(!scan.IsRunning || scan.ElapsedMilliseconds>=1000) Scan();
        if(bar==IntPtr.Zero) return;
        bool reveal=OnEdge(panel,p) || (shown && KeepOpen(p));
        if(reveal) grace.Restart();
        bool want=reveal || (shown && grace.IsRunning && grace.ElapsedMilliseconds<650);
        bool visible=IsWindowVisible(bar);
        if(visible!=want) {
            Info mi;
            if(!IsBar(bar) || !Monitor(bar,out mi) || mi.monitor.Bounds!=panel) {Reset();return;}
            ShowWindowAsync(bar,want ? ShowNoActivate : Hide);
        }
        shown=want;
    }
    public void Dispose() {
        timer.Stop();Restore();timer.Dispose();
    }
}
