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
    const uint Topmost=8,Caption=0x00c00000,Popup=0x80000000,Layered=0x80000,Tool=0x80,NoActivate=0x08000000;
    static readonly uint OwnPid=GetCurrentProcessId();

    internal static bool DesktopUnavailable() {
        Point mouse;
        return GetForegroundWindow()==IntPtr.Zero || !GetCursorPos(out mouse);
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
    static bool Covers(IntPtr h,Rectangle panel,uint ex) {
        uint pid;Rect r;int cloaked;
        if(!IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h,out r)) return false;
        GetWindowThreadProcessId(h,out pid);
        if(pid==OwnPid || !LooksLikeOverlay(panel,Rectangle.FromLTRB(r.left,r.top,r.right,r.bottom),
                Style(h,-16),ex)) return false;
        return DwmGetWindowAttribute(h,14,out cloaked,4)!=0 || cloaked==0;
    }
    internal static bool Interrupted(Rectangle panel) {
        var focus=GetForegroundWindow();
        Point mouse;
        if(focus==IntPtr.Zero || !GetCursorPos(out mouse)) return true;
        if(Covers(focus,panel,Style(focus,-20))) return true;
        bool overlay=false;
        // Only visit the always-on-top group, not the entire desktop at every tick.
        EnumWindows(delegate(IntPtr h,IntPtr unused) {
            uint ex=Style(h,-20);
            if((ex&Topmost)==0) return false;
            if(h!=focus && Covers(h,panel,ex)) overlay=true;
            return !overlay;
        },IntPtr.Zero);
        return overlay;
    }
}
