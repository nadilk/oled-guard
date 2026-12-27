using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

// The worker fills the back buffer. Only accepted samples become the reference.
sealed class Motion : IDisposable {
    const PixelFormat Format = PixelFormat.Format32bppRgb;
    Bitmap front, back;
    int previousSession = -1;
    int pendingSession=-1,referenceFormat,pendingFormat;
    bool pending;
    Result pendingResult;
    DesktopCapture capture;
    DateTime retryAfter;
    internal string Backend {get{return front==null?"Idle":(capture==null?"GDI":capture.FloatFrame?"DXGI HDR":"DXGI");}}
    internal string Error {get;private set;}
    public enum Result { First, Still, Moving, Interrupted }

    internal void Accept() {
        if(!pending) return;
        previousSession=pendingSession;
        referenceFormat=pendingFormat;
        var swap=front;front=back;back=swap;
        pending=false;
    }
    internal Result Stage(int session,int format,bool changed) {
        pendingSession=session;
        pendingFormat=format;
        pending=true;
        pendingResult=previousSession!=session || format!=referenceFormat ? Result.First :
            changed ? Result.Moving : Result.Still;
        return pendingResult;
    }
    internal Result NoFrame(int session) {
        if(pending && pendingSession==session) return pendingResult;
        return previousSession==session?Result.Still:Result.First;
    }
    public Result Sample(Rectangle screen, int session, IntPtr mask) {
        if(OverlayProbe.DesktopUnavailable()) return Result.Interrupted;
        var areas=AppAreas(screen,mask);
        if(areas.Count==0) {
            if(OverlayProbe.DesktopUnavailable()) return Result.Interrupted;
            // No application on the desktop: wallpaper animation cannot wake
            // the screen. Stop duplicating frames until a window appears.
            if(front!=null || capture!=null) Dispose();
            return Result.Still;
        }
        if (front == null || front.Size != screen.Size || (capture!=null && capture.ScreenBounds!=screen)) {
            Dispose();
            front = new Bitmap(screen.Width, screen.Height, Format);
            back = new Bitmap(screen.Width, screen.Height, Format);
        }
        bool first=previousSession!=session;
        if(DateTime.UtcNow>=retryAfter) {
            try {
                if(capture==null) { capture=new DesktopCapture(screen);first=true; }
                if(!capture.Read(back,first)) {
                    if(!first || previousSession!=session) return NoFrame(session);
                    if(!capture.Read(back,true)) throw new TimeoutException();
                }
                Error=null;
            } catch(Exception e) {
                if(capture!=null) capture.Dispose();
                capture=null;Error=e.GetType().Name+" 0x"+e.HResult.ToString("X");
                if(OverlayProbe.DesktopUnavailable()) return Result.Interrupted;
                retryAfter=DateTime.UtcNow.AddSeconds(60);
            }
        }
        if(capture==null) using (var g = Graphics.FromImage(back)) {
            if(OverlayProbe.DesktopUnavailable()) return Result.Interrupted;
            g.CopyFromScreen(screen.Location, Point.Empty, screen.Size, CopyPixelOperation.SourceCopy);
        }
        int format=capture==null?0:capture.FloatFrame?2:1;
        return Stage(session,format,previousSession==session && referenceFormat==format &&
            Changed(front,back,areas,format==1,format==2));
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int left,top,right,bottom; }
    delegate bool Visit(IntPtr h,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit f, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder s,int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int attr,out int val,int size);
    static List<Rectangle> AppAreas(Rectangle screen,IntPtr mask) {
        var areas=new List<Rectangle>();
        var name=new StringBuilder(256);
        EnumWindows(delegate(IntPtr h,IntPtr data) {
            Rect r; int hidden;
            if(h==mask || !IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h,out r)) return true;
            Rect frame;
            if(DwmGetWindowAttribute(h,9,out frame,16)==0) r=frame;
            var area=Rectangle.Intersect(screen,Rectangle.FromLTRB(r.left,r.top,r.right,r.bottom));
            if(area.Width<160 || area.Height<100) return true;
            GetClassName(h,name,256);
            switch(name.ToString()) {
                case "WorkerW": case "Progman": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd": return true;
            }
            if(DwmGetWindowAttribute(h,14,out hidden,4)==0 && hidden!=0) return true;
            area.Offset(-screen.Left,-screen.Top);
            areas.Add(area);
            return true;
        },IntPtr.Zero);
        return areas;
    }

    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")]
    static extern int DwmGetWindowAttribute(IntPtr h,int attr,out Rect val,int size);
    static bool InWindow(List<Rectangle> areas,int x,int y) {
        foreach(var rect in areas) if(rect.Contains(x,y)) return true;
        return false;
    }
    // The SDC420B DXGI path measured linear channel values (e.g. sRGB 119
    // arrived as 47). Compare in perceptual units so dark video is not lost.
    static readonly int[] Encoded=MakeTable();
    static int[] MakeTable() {
        int[] map=new int[256];
        for(int i=0;i<256;i++){
            double v=i/255.0;
            map[i]=(int)Math.Round(255*(v<=0.0031308 ? v*12.92 : 1.055*Math.Pow(v,1/2.4)-0.055));
        }
        return map;
    }
    internal static unsafe bool Changed(Bitmap a, Bitmap b, List<Rectangle> areas=null,bool linear=false,bool hdr=false) {
        if(areas!=null && areas.Count==0) return false;
        var r = new Rectangle(0, 0, a.Width, a.Height);
        if(areas!=null && areas.Contains(r)) areas=null;
        var x = a.LockBits(r, ImageLockMode.ReadOnly, Format);
        try {
            var y = b.LockBits(r, ImageLockMode.ReadOnly, Format);
            try {
                int pixels = 0, movingTiles = 0;
                int threshold=hdr ? 243 : 432;
                const int tile = 32;
                int cols=(r.Width+tile-1)/tile;
                int tiles = cols * ((r.Height+tile-1)/tile);
                // Rolling 320x192 region for smaller video windows. Scattered
                // animation in the desktop wallpaper is much less concentrated.
                const int rows=6, span=10;
                int[] history=new int[cols*rows], sums=new int[cols];
                for (int top=0; top<r.Height; top+=tile) {
                    int bottom = Math.Min(top+tile, r.Height);
                    int local=0;
                    for (int left=0; left<r.Width; left+=tile) {
                        int right = Math.Min(left+tile, r.Width);
                        int changed = 0;
                        // Only test individual coordinates on tiles that cross
                        // window edges. Empty tiles must advance the rolling sum.
                        bool any=areas==null,full=any;
                        if(areas!=null) {
                            var region=Rectangle.FromLTRB(left,top,right,bottom);
                            foreach(var rect in areas) {
                                if(rect.Contains(region)) {any=full=true;break;}
                                if(rect.IntersectsWith(region)) any=true;
                            }
                        }
                        if(any) for (int j=top; j<bottom; j++) {
                            int* p = (int*)((byte*)x.Scan0 + j*x.Stride);
                            int* q = (int*)((byte*)y.Scan0 + j*y.Stride);
                            for (int i=left; i<right; i++) {
                                int v = p[i], w = q[i];
                                if (v == w) continue;
                                int blue = (v&255)-(w&255);
                                int green = ((v>>8)&255)-((w>>8)&255);
                                int red = ((v>>16)&255)-((w>>16)&255);
                                int difference=red*red + green*green + blue*blue;
                                if(linear && difference<=432 && difference>0) {
                                    blue=Encoded[v&255]-Encoded[w&255];
                                    green=Encoded[(v>>8)&255]-Encoded[(w>>8)&255];
                                    red=Encoded[(v>>16)&255]-Encoded[(w>>16)&255];
                                    difference=red*red+green*green+blue*blue;
                                }
                                if (difference>threshold && (full || InWindow(areas,i,j))) changed++;
                            }
                        }
                        pixels += changed;
                        if (changed*10 >= (right-left)*(bottom-top)) movingTiles++;
                        if (pixels*100L >= r.Width*r.Height*8L || movingTiles*100 >= tiles*12) return true;
                        int col=left/tile, index=(top/tile%rows)*cols+col;
                        sums[col]+=changed-history[index];
                        history[index]=changed;
                        local+=sums[col];
                        if(col>=span) local-=sums[col-span];
                        if(local*10 > span*rows*tile*tile*4) {
                            if(areas==null) return true;
                            foreach(var rect in areas)
                                if(rect.Contains(right-span*tile/2,bottom-rows*tile/2)) return true;
                        }
                    }
                }
                return false;
            } finally { b.UnlockBits(y); }
        } finally { a.UnlockBits(x); }
    }
    public void Reopen() {
        if(capture!=null) capture.Dispose();
        capture=null;
        pending=false;
        retryAfter=DateTime.MinValue;
        Error=null;
    }
    public void Dispose() {
        if(capture!=null) capture.Dispose();
        capture=null;
        if (front!=null) front.Dispose();
        if (back!=null) back.Dispose();
        front=back=null;
        pending=false;
        previousSession=-1;
    }
}
