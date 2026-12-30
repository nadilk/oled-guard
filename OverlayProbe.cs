using System;
using System.Drawing;
using System.Runtime.InteropServices;

// Detect desktop interruptions without relying on app names or window titles.
internal static class OverlayProbe {
    delegate bool Visit(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit,IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern uint Style(IntPtr window,int index);
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int left,top,right,bottom;}
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window,int attr,out int value,int size);
    const uint Topmost=8,Caption=0x00c00000,Popup=0x80000000,Layered=0x80000,Tool=0x80,NoActivate=0x08000000,Transparent=0x20;
    static readonly uint OwnPid=GetCurrentProcessId();

    internal static bool DesktopUnavailable() {
        Point mouse;
        return GetForegroundWindow()==IntPtr.Zero || !GetCursorPos(out mouse);
    }
    internal enum State { Clear, Interrupted, Activity }
    // Count a large click-through cursor layer as active use even when
    // the application drawing it does not own keyboard focus.
    internal static State Classify(uint ex) {
        const uint flags=Layered|Transparent|NoActivate|Tool;
        return (ex&flags)==flags ? State.Activity : State.Interrupted;
    }
    internal static bool LooksLikeOverlay(Rectangle panel,Rectangle bounds,uint style,uint ex) {
        if(panel.IsEmpty) return false;
        // Some modern tool windows keep WS_CAPTION even with no visible title bar.
        if((style&Caption)==Caption && (ex&(Topmost|Tool))!=(Topmost|Tool)) return false;
        var area=Rectangle.Intersect(panel,bounds);
        if((long)area.Width*area.Height*10<(long)panel.Width*panel.Height*8) return false;
        bool spans=bounds.Width>panel.Width+32 || bounds.Height>panel.Height+32;
        return (spans && (ex&Topmost)!=0) || (ex&(Layered|Tool|NoActivate))!=0 ||
            ((ex&Topmost)!=0 && (style&Popup)!=0);
    }
    internal static bool Covers(IntPtr h,Rectangle panel) {
        return Covers(h,panel,Style(h,-20));
    }
    static bool Covers(IntPtr h,Rectangle panel,uint ex) {
        uint pid;Rect r;int cloaked;
        if(!IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h,out r)) return false;
        GetWindowThreadProcessId(h,out pid);
        if(pid==OwnPid || !LooksLikeOverlay(panel,Rectangle.FromLTRB(r.left,r.top,r.right,r.bottom),
                Style(h,-16),ex)) return false;
        return DwmGetWindowAttribute(h,14,out cloaked,4)!=0 || cloaked==0;
    }
    internal static State Inspect(Rectangle panel) {
        IntPtr unused;
        return Inspect(panel,IntPtr.Zero,out unused);
    }
    internal static State Inspect(Rectangle panel,IntPtr mask,out IntPtr taskbarAbove) {
        taskbarAbove=IntPtr.Zero;
        var focus=GetForegroundWindow();
        Point mouse;
        if(focus==IntPtr.Zero || !GetCursorPos(out mouse)) return State.Interrupted;
        uint style=Style(focus,-20);
        State overlay=Covers(focus,panel,style)?Classify(style):State.Clear;
        // Explorer may raise the taskbar within the topmost group after Task View.
        // Reuse this top-down scan and stop looking for a bar at the mask.
        IntPtr bar=IntPtr.Zero;
        EnumWindows(delegate(IntPtr h,IntPtr unused) {
            uint ex=Style(h,-20);
            if((ex&Topmost)==0) return false;
            if(h==mask) mask=IntPtr.Zero;
            else if(mask!=IntPtr.Zero && bar==IntPtr.Zero && OledTaskbar.VisibleOn(h,panel)) bar=h;
            if(h!=focus && Covers(h,panel,ex)) overlay=Classify(ex);
            return overlay!=State.Activity;
        },IntPtr.Zero);
        taskbarAbove=bar;
        return overlay;
    }
}
