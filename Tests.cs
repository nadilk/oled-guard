using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

class Tests {
    static void Check(string test, bool ok) {
        if(!ok) throw new Exception(test);
        Console.WriteLine("PASS "+test);
    }
    static void Main() {
        Check("internal laptop connection",InternalDisplay.Embedded(0x80000000) && InternalDisplay.Embedded(11));
        Check("exclude HDMI and external DP",!InternalDisplay.Embedded(5) && !InternalDisplay.Embedded(10));
        var testFolder=Path.Combine(Path.GetTempPath(),"OLED-Guard-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testFolder);
        try {
            var toggle=new Startup(testFolder,Path.Combine(testFolder,"OLED-Guard.exe"));
            Check("no shortcut initially",!toggle.Registered);
            toggle.Set(true);
            Check("enable login",toggle.Registered);
            toggle.Set(false);
            Check("disable login",!toggle.Registered);
        } finally {Directory.Delete(testFolder);}
        string prefs=Path.Combine(Path.GetTempPath(),"OLED-"+Guid.NewGuid().ToString("N")+".ini");
        try {
            Check("initial delay",Preferences.Read(prefs).Delay==180 && Preferences.Read(prefs,true).Delay==10);
            new Preferences {Delay=60,Paused=true,AutoHide=false}.Save(prefs);
            var saved=Preferences.Read(prefs,true);
            Check("saved settings override first-run shortcut",saved.Delay==60 && saved.Paused && !saved.AutoHide);
            saved.Delay=300; saved.Paused=false; saved.AutoHide=true; saved.Save(prefs);
            saved=Preferences.Read(prefs);
            Check("atomic replace",saved.Delay==300 && !saved.Paused && saved.AutoHide);
            File.WriteAllText(prefs,"DelaySeconds=-30\nPaused=?\nAutoHide=False\n");
            saved=Preferences.Read(prefs);
            Check("invalid setting isolated",saved.Delay==180 && !saved.Paused && !saved.AutoHide);
        } finally { if(File.Exists(prefs)) File.Delete(prefs); }
        Check("countdown rounds up",Guard.Countdown(180,78.26)=="До затемнения 01:42");
        Check("wait for final sample",Guard.Countdown(10,12)=="Проверка перед затемнением");
        Check("selected delay label",Guard.DelayLabel(30)=="30 с" && Guard.DelayLabel(180)=="3 мин");
        var panel=new Rectangle(-2560,-81,2560,1600);
        var other=new Rectangle(0,0,2560,1440);
        var cursor=new Point(300,300);
        Check("native auto-hide with OLED alone",OledTaskbar.NativeHide(1,panel));
        Check("external alone pinned",!OledTaskbar.NativeHide(1,Rectangle.Empty));
        Check("two external bars pinned",!OledTaskbar.NativeHide(3,panel));
        Check("reveal at lower OLED edge",OledTaskbar.OnEdge(panel,new Point(-100,1518)));
        Check("ignore outside OLED",!OledTaskbar.OnEdge(panel,new Point(0,1518)));
        Check("ignore normal OLED content",!OledTaskbar.OnEdge(panel,new Point(-20,1513)));
        Check("ignore external edge",!OledTaskbar.OnEdge(panel,new Point(1250,1439)));
        Check("only notebook",!Guard.EnabledFor(1,false));
        Check("external connected",Guard.EnabledFor(2,false) && Guard.EnabledFor(3,false));
        Check("no remote session",!Guard.EnabledFor(2,true));
        Check("no panel",!Guard.MayCover(Rectangle.Empty,cursor,other));
        Check("no known focus",!Guard.MayCover(panel,cursor,Rectangle.Empty));
        Check("focus on OLED",!Guard.MayCover(panel,cursor,panel));
        Check("cursor on OLED",!Guard.MayCover(panel,new Point(-1,1500),other));
        Check("using external",Guard.MayCover(panel,cursor,other));
        const PixelFormat fmt=PixelFormat.Format32bppRgb;
        using(var a=new Bitmap(2560,1600,fmt))
        using(var b=new Bitmap(2560,1600,fmt)) {
            using(var g=Graphics.FromImage(a)) g.Clear(Color.Black);
            using(var g=Graphics.FromImage(b)) g.Clear(Color.Black);
            Check("static frame",!Motion.Changed(a,b));
            using(var g=Graphics.FromImage(b)) g.FillRectangle(Brushes.White,0,0,200,50);
            Check("small counter",!Motion.Changed(a,b));
            using(var g=Graphics.FromImage(b)) g.Clear(Color.FromArgb(5,5,5));
            Check("low amplitude noise",!Motion.Changed(a,b));
            using(var g=Graphics.FromImage(a)) g.Clear(Color.FromArgb(4,4,4));
            using(var g=Graphics.FromImage(b)) g.Clear(Color.FromArgb(8,8,8));
            Check("DXGI dark motion",Motion.Changed(a,b,null,true));
            using(var g=Graphics.FromImage(a)) g.Clear(Color.Black);
            using(var g=Graphics.FromImage(b)) g.Clear(Color.Black);
            using(var g=Graphics.FromImage(b)) g.FillRectangle(Brushes.White,1500,210,480,270);
            Check("video area",Motion.Changed(a,b));
            var areas=new System.Collections.Generic.List<Rectangle>();
            Check("small animated wallpaper area",!Motion.Changed(a,b,areas));
            areas.Add(new Rectangle(1500,210,480,270));
            Check("video inside app",Motion.Changed(a,b,areas));
            using(var g=Graphics.FromImage(b)) {
                g.Clear(Color.Black);
                for(int j=0;j<15;j++) for(int i=0;i<16;i++)
                    g.FillRectangle(Brushes.White,i*64,j*64,12,12);
            }
            Check("sparse background animation",!Motion.Changed(a,b));
            using(var g=Graphics.FromImage(b)) {
                for(int j=0;j<24;j++) for(int i=0;i<32;i++)
                    g.FillRectangle(Brushes.White,i*64,j*64,12,12);
            }
            Check("distributed motion",Motion.Changed(a,b));
            areas.Clear();
            Check("distributed wallpaper on empty desktop",!Motion.Changed(a,b,areas,true));
            using(var g=Graphics.FromImage(b)) g.Clear(Color.White);
            Check("full wallpaper change",!Motion.Changed(a,b,areas,true));
            var stillWindow=new Rectangle(333,127,1441,931);
            areas.Add(stillWindow);
            using(var g=Graphics.FromImage(b)) g.FillRectangle(Brushes.Black,stillWindow);
            Check("wallpaper outside a static app including edge pixels",!Motion.Changed(a,b,areas,true));
            areas.Add(new Rectangle(360,130,1000,700));
            Check("overlap does not admit wallpaper",!Motion.Changed(a,b,areas,true));
            using(var g=Graphics.FromImage(b)) g.FillRectangle(Brushes.White,512,288,510,305);
            Check("small video still wakes over animated wallpaper",Motion.Changed(a,b,areas,true));
            areas.Clear(); areas.Add(new Rectangle(0,0,2560,1600));
            Check("maximized app still detects motion",Motion.Changed(a,b,areas,true));
        }
        using(var a=new Bitmap(721,405,fmt))
        using(var b=new Bitmap(721,405,fmt)) {
            using(var g=Graphics.FromImage(b)) g.FillRectangle(Brushes.White,511,255,210,150);
            Check("partial edge tiles",Motion.Changed(a,b));
        }
    }
}
