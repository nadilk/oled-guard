using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

class Tests {
    static bool Invalid(string json) {
        try {Release.Parse(json,false);return false;}
        catch(InvalidDataException) {return true;}
    }
    static void TestUpdates() {
        const string hash="ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        const string name="OLED-Guard-Setup-1.10.0-x64.exe";
        string json=@"{'tag_name':'v1.10.0','draft':false,'prerelease':false,'assets':[{
          'name':'"+name+"','browser_download_url':'"+Release.Page+"/download/v1.10.0/"+name+
          "','size':3,'digest':'sha256:"+hash+"'}]}";
        json=json.Replace('\'','"');
        var setup=Release.Parse(json,false);
        Check("numeric stable version",setup.Version>new Version("1.9.0") && !setup.Portable);
        Check("portable asset",Release.Parse(json.Replace(name,"OLED-Guard.exe"),true).Portable);
        Check("reject pre-release",Invalid(json.Replace("false","true")) &&
            Invalid(json.Replace("1.10.0","1.10.0-beta")));
        Check("reject draft",Invalid(json.Replace("\"draft\":false","\"draft\":true")));
        Check("reject unexpected host",Invalid(json.Replace("github.com","github.com.example.org")));
        Check("reject wrong project",Invalid(json.Replace("nadilk/","other/")));
        Check("reject wrong asset",Invalid(json.Replace("x64","arm64")));
        Check("reject missing digest",Invalid(json.Replace(hash,"")));
        Check("reject invalid size",Invalid(json.Replace("\"size\":3","\"size\":-1")));
        using(var stream=new MemoryStream(System.Text.Encoding.ASCII.GetBytes("abc"))) {
            Check("valid payload",Release.Matches(stream,setup.Size,setup.Digest));
            Check("truncated payload",!Release.Matches(stream,4,hash));
            stream.Position=0;stream.WriteByte(0);
            Check("modified payload",!Release.Matches(stream,setup.Size,setup.Digest));
        }
    }
    static void Check(string test, bool ok) {
        if(!ok) throw new Exception(test);
        Console.WriteLine("PASS "+test);
    }
    static void TestCoveredDisplay() {
        // Exercise real WinForms visibility changes without covering a monitor.
        var desktop=System.Windows.Forms.SystemInformation.VirtualScreen;
        var outside=new Rectangle(desktop.Left-512,desktop.Top-512,32,32);
        var display=new DisplayInfo {Bounds=outside};
        using(var mask=new DisplayGuard(display,new Preferences {Delay=180},2)) {
            mask.ApplySample(Motion.Result.First);
            mask.Bounds=outside;
            mask.Show();
            int hides=0;
            mask.VisibleChanged+=delegate {if(!mask.Visible) hides++;};
            mask.ApplySample(Motion.Result.Moving);
            Check("do not uncover on first change",mask.Visible);
            mask.ApplySample(Motion.Result.Still);
            Check("reverted flash never uncovers",hides==0 && mask.Visible && mask.Status=="Экран затемнён");
            mask.ApplySample(Motion.Result.First);
            mask.ApplySample(Motion.Result.Still);
            Check("transient window over empty desktop",hides==0 && mask.Visible);
            mask.ApplySample(Motion.Result.Moving);
            mask.ApplySample(Motion.Result.Moving);
            Check("confirmed movement uncovers",hides==1 && !mask.Visible);
            mask.ApplySample(Motion.Result.Still);
            mask.Show();
            mask.ApplySample(Motion.Result.First);
            mask.ApplySample(Motion.Result.First);
            Check("persistent new window uncovers",hides==2 && !mask.Visible);
            mask.Show();
            mask.ApplySample(Motion.Result.Moving);
            mask.SuspendCapture();
            mask.SuspendCapture();
            Check("interruption preserves mask",hides==2 && mask.Visible);
            mask.Wake("Экран используется");
            Check("explicit wake during interruption",hides==3 && !mask.Visible);
        }
    }
    sealed class FakeBrightness : IBrightnessDevice {
        internal int Value=50,Writes;
        internal bool Fail;
        public int Read() {return Value;}
        public void Set(int value) {if(Fail) throw new IOException();Value=value;Writes++;}
    }
    static void TestBrightness() {
        const string path=@"\\?\DISPLAY#Panel#4&A&UID12#{guid}";
        Check("exact WMI path",WmiBrightness.Matches(path,@"DISPLAY\PANEL\4&A&UID12_0"));
        Check("other connector excluded",!WmiBrightness.Matches(path,@"DISPLAY\PANEL\4&A&UID123_0"));
        Check("invalid path excluded",!WmiBrightness.Matches(null,"") && !WmiBrightness.Matches("x","x"));
        var settings=new Preferences {Delay=60,Brightness=15};
        var device=new FakeBrightness();
        using(var mask=new DisplayGuard(new DisplayInfo(),settings,3,device)) {
            mask.ApplySample(Motion.Result.Still);
            mask.ApplySample(Motion.Result.Still);
            Check("no early dim",!mask.Protected && device.Writes==0);
            mask.Protect();
            Check("dim without a black window",mask.Protected && !mask.Visible && device.Value==15);
            mask.ApplySample(Motion.Result.Moving);
            mask.ApplySample(Motion.Result.Still);
            mask.SuspendCapture();
            Check("flash and interruption preserve brightness",device.Writes==1 && device.Value==15);
            mask.HandleOverlay(OverlayProbe.State.Activity);
            Check("cursor layer restores brightness",!mask.Protected && device.Value==50 && device.Writes==2);
            mask.ApplySample(Motion.Result.Still);
            mask.Protect();
            mask.ApplySample(Motion.Result.Moving);
            mask.ApplySample(Motion.Result.Moving);
            Check("motion restores brightness",device.Value==50 && !mask.Protected);
            mask.Protect();
            device.Value=39;
            mask.Wake("input");
            Check("manual change wins",device.Value==39 && !mask.Protected);
            device.Value=8;
            int writes=device.Writes;
            mask.Protect();
            mask.Wake("input");
            Check("never brighten a dimmer display",device.Value==8 && writes==device.Writes);
            device.Value=45;
            device.Fail=true;
            mask.Protect();
            Check("no black fallback on WMI failure",!mask.Visible && !mask.Protected && device.Value==45);
            device.Fail=false;
            mask.Protect();
            Check("read current value at each dim",device.Value==15);
        }
        Check("dispose restores on exit or pause",device.Value==45);
    }
    [STAThread]
    static void Main() {
        TestUpdates();
        TestCoveredDisplay();
        TestBrightness();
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
            File.WriteAllText(prefs,"DelaySeconds=60\nPaused=True\nAutoHide=False\n");
            var saved=Preferences.Read(prefs,true);
            Check("old configuration retains black mode",saved.Brightness==0);
            saved.Brightness=15;
            saved.Save(prefs);
            var reload=Preferences.Read(prefs);
            Check("one minute brightness mode persists",reload.Brightness==15 && reload.Delay==60);
            File.WriteAllText(prefs,"Brightness=101");
            Check("reject unknown mode",Preferences.Read(prefs).Brightness==0);
            var first=InternalDisplay.Key(false,"Monitor#One");
            var second=InternalDisplay.Key(false,"Monitor#Two");
            Check("distinct displays",first!=second && first==InternalDisplay.Key(false,"MONITOR#ONE"));
            Check("laptop stable across paths",InternalDisplay.Key(true,"New")=="Internal");
            Check("no unknown external",InternalDisplay.Key(false,null)==null);
            Check("legacy migration",saved.Selected.SetEquals(new[]{"Internal"}) && saved.CheckUpdates);
            Check("external defaults off",!saved.Selected.Contains(first) && !saved.HideBar(first));
            saved.Selected.Add(first);
            saved.CheckUpdates=false;
            Check("saved settings override first-run shortcut",saved.Delay==60 && saved.Paused && !saved.AutoHide);
            saved.Delay=300; saved.Paused=false; saved.AutoHide=true; saved.Save(prefs);
            saved=Preferences.Read(prefs);
            Check("hide only on selected monitors",saved.HideBar(first) && saved.HideBar("Internal") && !saved.HideBar(second));
            Check("update opt-out",!saved.CheckUpdates);
            Check("no device path saved",!File.ReadAllText(prefs).Contains("Monitor#One"));
            Check("atomic replace",saved.Delay==300 && !saved.Paused && saved.AutoHide);
            saved.AutoHide=false;
            Check("single checkbox",!saved.HideBar(first) && !saved.HideBar("Internal") && saved.Selected.Count==2);
            saved.Selected.Clear();saved.Save(prefs);
            Check("empty selection survives",Preferences.Read(prefs).Selected.Count==0);
            File.WriteAllText(prefs,"Internal.DelaySeconds=60\nInternal.AutoHide=True\nInternal.Dim=True\n"+
                first+".Dim=True\n"+first+".DelaySeconds=300\n"+first+".AutoHide=False\n"+second+".AutoHide=True\n");
            saved=Preferences.Read(prefs);
            Check("1.1: preserve dim selection",saved.Selected.SetEquals(new[]{"Internal",first}));
            Check("1.1: mixed taskbar opt-in",!saved.AutoHide && saved.Delay==60);
            File.WriteAllText(prefs,"Internal.Dim=False\n"+first+".Dim=True\n"+first+".DelaySeconds=30\n"+first+".AutoHide=True\n");
            saved=Preferences.Read(prefs);
            Check("1.1: external only",saved.Selected.SetEquals(new[]{first}) && saved.Delay==30 && saved.HideBar(first));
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
        Check("one local display",Guard.EnabledFor(1,false) && !Guard.EnabledFor(0,false));
        Check("single remote display excluded",!Guard.EnabledFor(1,true));
        uint? input=null;
        Check("single initial input",!DisplayGuard.IdleSinceLastCheck(ref input,1234));
        Check("single idle with cursor on screen",DisplayGuard.IdleSinceLastCheck(ref input,1234));
        Check("single input wakes",!DisplayGuard.IdleSinceLastCheck(ref input,1250));
        Check("single tick wrap wakes",!DisplayGuard.IdleSinceLastCheck(ref input,0));
        Check("borderless topmost overlay",OverlayProbe.LooksLikeOverlay(panel,panel,0x80000000,8));
        Check("layered overlay",OverlayProbe.LooksLikeOverlay(panel,panel,0,0x80000));
        Check("virtual desktop overlay",OverlayProbe.LooksLikeOverlay(panel,Rectangle.Union(panel,other),0x80000000,8));
        Check("ordinary editor",!OverlayProbe.LooksLikeOverlay(panel,panel,0x00c00000,8));
        Check("modern clipping tool window",OverlayProbe.LooksLikeOverlay(panel,panel,0x14c00000,0x200188));
        const uint cursorLayer=0x080800a8;
        Check("click-through cursor layer counts as activity",OverlayProbe.Classify(cursorLayer)==OverlayProbe.State.Activity);
        Check("cursor layer spanning all displays covers panel",
            OverlayProbe.LooksLikeOverlay(panel,Rectangle.Union(panel,other),0x94000000,cursorLayer));
        Check("interactive layered overlay still suspends",OverlayProbe.LooksLikeOverlay(panel,panel,0x94000000,cursorLayer & ~0x20u));
        Check("ordinary overlay still pauses",OverlayProbe.Classify(cursorLayer & ~0x08000000u)==OverlayProbe.State.Interrupted);
        Check("unrelated overlay",!OverlayProbe.LooksLikeOverlay(panel,other,0x80000000,8));
        Check("small popup",!OverlayProbe.LooksLikeOverlay(panel,new Rectangle(-700,300,400,300),0x80000000,8));
        using(var motion=new Motion()) {
            Check("new reference",motion.Stage(1,2,false)==Motion.Result.First);
            motion.Accept();
            Check("candidate flash",motion.Stage(1,2,true)==Motion.Result.Moving);
            Check("pending survives no DXGI frame",motion.NoFrame(1)==Motion.Result.Moving);
            motion.Reopen();
            Check("same picture after overlay",motion.Stage(1,2,false)==Motion.Result.Still);
            motion.Accept();
            motion.Reopen();
            Check("actual change under overlay",motion.Stage(1,2,true)==Motion.Result.Moving);
            motion.Accept();
            Check("steady after accepted frame",motion.NoFrame(1)==Motion.Result.Still);
            Check("format change",motion.Stage(1,1,false)==Motion.Result.First);
            Check("new focus session",motion.Stage(2,2,false)==Motion.Result.First);
        }
        Check("external connected",Guard.EnabledFor(2,false) && Guard.EnabledFor(3,false));
        Check("no remote session",!Guard.EnabledFor(2,true));
        Check("no panel",!Guard.MayCover(Rectangle.Empty,cursor,other));
        Check("no known focus",!Guard.MayCover(panel,cursor,Rectangle.Empty));
        Check("focus on OLED",!Guard.MayCover(panel,cursor,panel));
        Check("cursor on OLED",!Guard.MayCover(panel,new Point(-1,1500),other));
        Check("using external",Guard.MayCover(panel,cursor,other));
        var visit=new PointerVisit();
        var edge=new Point(-1,300);
        Check("no new mask on brief entry",!visit.Ready(panel,edge,other,false,100) && visit.Pending);
        Check("movement within grace",!visit.Ready(panel,new Point(-100,400),other,false,630) && visit.Pending);
        Check("brief crossing keeps timer",visit.Ready(panel,cursor,other,false,690) && !visit.Pending);
        Check("new visit gets own grace",!visit.Ready(panel,edge,other,false,800) && visit.Pending);
        Check("749ms stays covered",!visit.Ready(panel,edge,other,false,1549) && visit.Pending);
        Check("750ms wakes",!visit.Ready(panel,edge,other,false,1550) && !visit.Pending);
        Check("remaining on panel keeps it awake",!visit.Ready(panel,edge,other,false,2500) && !visit.Pending);
        visit.Leave();
        visit.Enter(3000);
        visit.Enter(3700);
        Check("mouse moves do not extend grace",!visit.Ready(panel,edge,other,false,3751) && !visit.Pending);
        visit.Leave();
        visit.Ready(panel,edge,other,false,4000);
        Check("button bypasses grace",!visit.Ready(panel,edge,other,true,4001) && !visit.Pending);
        visit.Ready(panel,edge,other,false,4100);
        Check("focus bypasses grace",!visit.Ready(panel,edge,panel,false,4101) && !visit.Pending);
        Check("unknown focus fails open",!visit.Ready(panel,edge,Rectangle.Empty,false,4200) && !visit.Pending);
        Check("overlay focus alone keeps cover",visit.Ready(panel,cursor,panel,false,4201,true));
        Check("pointer grace under overlay",!visit.Ready(panel,edge,panel,false,4202,true) && visit.Pending);
        Check("pointer wakes under overlay",!visit.Ready(panel,edge,panel,false,4952,true) && !visit.Pending);
        Check("other monitor drag ignored",visit.Ready(panel,cursor,other,true,4500) && !visit.Pending);
        var portrait=new Rectangle(2560,-255,1080,1920);
        Check("independent screens",Guard.MayCover(portrait,cursor,other) &&
            !Guard.MayCover(other,cursor,other) && Guard.MayCover(panel,cursor,other));
        Check("cursor and focus can protect two screens",!Guard.MayCover(portrait,new Point(2600,0),other)
            && !Guard.MayCover(other,new Point(2600,0),other));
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
