using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// A private cursor for the mask window only. Never replace a system cursor
// or adjust the thread's ShowCursor counter.
internal sealed class DimmedPointer : IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct CursorInfo {
        public int size,flags;
        public IntPtr handle;
        public Point position;
    }
    [StructLayout(LayoutKind.Sequential)] struct IconInfo {
        public int icon,x,y;
        public IntPtr mask,color;
    }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] static extern IntPtr GetCursor();
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr pointer,out IconInfo info);
    [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc,int x,int y,IntPtr icon,
        int width,int height,int frame,IntPtr brush,uint flags);
    [DllImport("user32.dll")] static extern IntPtr CreateIconIndirect(ref IconInfo info);
    [DllImport("user32.dll")] static extern bool DestroyCursor(IntPtr pointer);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateBitmap(int width,int height,int planes,int depth,int[] pixels);
    internal IntPtr Handle {get;private set;}

    internal void Capture(int opacity) {
        var info=new CursorInfo {size=Marshal.SizeOf(typeof(CursorInfo))};
        Create(opacity>0 && GetCursorInfo(ref info) && info.flags==1?info.handle:IntPtr.Zero,opacity);
    }
    internal void Create(IntPtr source,int opacity) {
        Dispose();
        IconInfo original;
        if(opacity==0 || source==IntPtr.Zero || !GetIconInfo(source,out original)) return;
        var copy=new IconInfo {x=original.x,y=original.y};
        try {
            Size size;
            using(var mask=Image.FromHbitmap(original.mask)) size=mask.Size;
            // Monochrome pointers keep both AND and XOR in a double-height mask.
            if(original.color==IntPtr.Zero) size.Height/=2;
            int w=size.Width,h=size.Height;
            if(w<1 || h<1 || w>512 || h>512) return;
            int k=100-opacity;
            using(var dark=Render(source,size,Color.Black))
            using(var light=Render(source,size,Color.White)) {
                if(dark==null || light==null) return;
                var pixels=new int[w*h];
                for(int y=0;y<h;y++) for(int x=0;x<w;x++) {
                    var c=dark.GetPixel(x,y);
                    // Recover coverage from two backgrounds. RGB over black
                    // is already premultiplied. Freeze XOR pixels as light.
                    int alpha=255-Math.Max(0,light.GetPixel(x,y).R-c.R);
                    pixels[y*w+x]=(alpha<<24) | ((c.R*k/100)<<16) | ((c.G*k/100)<<8) | (c.B*k/100);
                }
                copy.color=CreateBitmap(w,h,1,32,pixels);
                copy.mask=CreateBitmap(w,h,1,1,null);
                if(copy.mask!=IntPtr.Zero && copy.color!=IntPtr.Zero)
                    Handle=CreateIconIndirect(ref copy);
            }
        } finally {
            if(original.mask!=IntPtr.Zero) DeleteObject(original.mask);
            if(original.color!=IntPtr.Zero) DeleteObject(original.color);
            if(copy.mask!=IntPtr.Zero) DeleteObject(copy.mask);
            if(copy.color!=IntPtr.Zero) DeleteObject(copy.color);
        }
    }
    internal static Bitmap Render(IntPtr source,Size size,Color background) {
        var image=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb);
        bool ok;
        using(var g=Graphics.FromImage(image)) {
            g.Clear(background);
            var dc=g.GetHdc();
            try {ok=DrawIconEx(dc,0,0,source,size.Width,size.Height,0,IntPtr.Zero,3);}
            finally {g.ReleaseHdc(dc);}
        }
        if(ok) return image;
        image.Dispose();
        return null;
    }
    internal void Apply() {SetCursor(Handle);}
    public void Dispose() {
        if(Handle==IntPtr.Zero) return;
        // GetCursor is local to our input queue. Do not destroy a selected cursor.
        if(GetCursor()==Handle) SetCursor(System.Windows.Forms.Cursors.Default.Handle);
        DestroyCursor(Handle);
        Handle=IntPtr.Zero;
    }
}
