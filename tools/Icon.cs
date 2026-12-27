using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Render each size separately. Smaller tray icons get a heavier bezel.
class IconBuilder {
    static GraphicsPath Box(float x,float y,float w,float h,float r) {
        var p=new GraphicsPath(); var d=r*2;
        p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);
        p.CloseFigure();return p;
    }
    static byte[] Render(int size) {
        const int scale=4;
        using(var big=new Bitmap(size*scale,size*scale))
        using(var g=Graphics.FromImage(big))
        using(var ink=new LinearGradientBrush(new Point(36,20),new Point(208,228),
            Color.FromArgb(119,255,228),Color.FromArgb(44,131,255)))
        using(var night=new LinearGradientBrush(new Point(55,45),new Point(175,198),
            Color.FromArgb(20,39,81),Color.FromArgb(3,8,32))) {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            ink.WrapMode=night.WrapMode=WrapMode.TileFlipXY;
            g.ScaleTransform(size*scale/256f,size*scale/256f);
            bool small=size<=24;
            using(var neck=Box(110,180,36,47,5))
            using(var baseBar=Box(63,215,130,small?21:17,8))
            using(var outer=Box(4,25,248,174,31))
            using(var inner=small?Box(22,43,212,138,16):Box(17,38,222,148,20)) {
                g.FillPath(ink,neck);g.FillPath(ink,baseBar);
                g.FillPath(ink,outer);g.FillPath(night,inner);
            }
            using(var crescent=new GraphicsPath()) {
                crescent.AddBezier(136,55,58,52,49,158,118,168);
                crescent.AddBezier(118,168,148,173,175,155,181,128);
                crescent.AddBezier(181,128,136,142,107,92,136,55);
                g.FillPath(ink,crescent);
            }
            using(var star=new GraphicsPath()) {
                star.AddBezier(170,54,174,76,176,78,197,82);
                star.AddBezier(197,82,176,86,174,88,170,110);
                star.AddBezier(170,110,166,88,164,86,143,82);
                star.AddBezier(143,82,164,78,166,76,170,54);
                g.FillPath(Brushes.White,star);
            }
            using(var bmp=new Bitmap(size,size))
            using(var outG=Graphics.FromImage(bmp))
            using(var stream=new MemoryStream()) {
                outG.InterpolationMode=InterpolationMode.HighQualityBicubic;
                outG.PixelOffsetMode=PixelOffsetMode.HighQuality;
                outG.DrawImage(big,0,0,size,size);
                bmp.Save(stream,ImageFormat.Png);
                return stream.ToArray();
            }
        }
    }
    static void Main() {
        int[] sizes={16,20,24,32,40,48,64,96,128,256};
        var png=Array.ConvertAll(sizes,Render);
        using(var f=new BinaryWriter(File.Create("assets/OLED-Guard.ico"))) {
            f.Write((ushort)0);f.Write((ushort)1);f.Write((ushort)sizes.Length);
            int pos=6+16*sizes.Length;
            for(int i=0;i<sizes.Length;i++) {
                f.Write((byte)sizes[i]);f.Write((byte)sizes[i]);f.Write((ushort)0);
                f.Write((ushort)1);f.Write((ushort)32);
                f.Write(png[i].Length);f.Write(pos);pos+=png[i].Length;
            }
            foreach(byte[] data in png) f.Write(data);
        }
        File.WriteAllBytes("assets/OLED-Guard.png",png[png.Length-1]);
    }
}
