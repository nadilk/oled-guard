using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Globalization;
using System.Windows.Forms;

class Tests {
    static bool Invalid(string json,bool portable=false) {
        try {Release.Parse(json,portable);return false;}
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
        var standalone=json.Replace(name,"OLED-Guard-Portable.exe");
        var portable=Release.Parse(standalone,true);
        Check("portable asset",portable.Portable && portable.Url.EndsWith("/OLED-Guard-Portable.exe"));
        Check("editions never cross-update",Invalid(json,true) && Invalid(standalone));
        Check("reject legacy asset as portable",Invalid(json.Replace(name,"OLED-Guard.exe"),true));
        Check("reject mismatched portable URL",Invalid(standalone.Replace("/OLED-Guard-Portable.exe","/OLED-Guard.exe"),true));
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
    static void TestEdition() {
#if PORTABLE
        Check("portable identity",Edition.Portable && Application.ProductName=="OLED Guard Portable");
        Check("portable settings follow executable",Preferences.FilePath==Path.Combine(Application.StartupPath,"settings.ini"));
#else
        Check("installed identity",!Edition.Portable && Application.ProductName=="OLED Guard");
        Check("installed settings remain in LocalAppData",Preferences.FilePath==Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OLED-Guard","settings.ini"));
#endif
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr GetProp(IntPtr handle,string key);
    sealed class HideCounter : System.Windows.Forms.NativeWindow {
        readonly DisplayGuard mask;
        bool shown;
        internal int Count;
        internal HideCounter(DisplayGuard mask) {
            this.mask=mask;
            shown=mask.Dimmed;
            AssignHandle(mask.Handle);
        }
        protected override void WndProc(ref System.Windows.Forms.Message m) {
            if(m.Msg==0x47) { // WM_WINDOWPOSCHANGED
                if(shown && !mask.Dimmed) Count++;
                shown=mask.Dimmed;
            }
            base.WndProc(ref m);
        }
    }
    static void TestCoveredDisplay() {
        // Exercise real WinForms visibility changes without covering a monitor.
        var desktop=System.Windows.Forms.SystemInformation.VirtualScreen;
        var outside=new Rectangle(desktop.Left-512,desktop.Top-512,32,32);
        var display=new DisplayInfo {Bounds=outside};
        using(var mask=new DisplayGuard(display,new Preferences {Delay=180},2)) {
            mask.ApplySample(Motion.Result.First);
            mask.Protect();
            var hides=new HideCounter(mask);
            Check("black mask opts out of fullscreen",GetProp(mask.Handle,"NonRudeHWND")==new IntPtr(1));
            mask.ApplySample(Motion.Result.Moving);
            Check("do not uncover on first change",mask.Dimmed);
            mask.ApplySample(Motion.Result.Still);
            Check("reverted flash never uncovers",hides.Count==0 && mask.Dimmed && mask.Status=="Экран затемнён");
            mask.ApplySample(Motion.Result.First);
            mask.ApplySample(Motion.Result.Still);
            Check("transient window over empty desktop",hides.Count==0 && mask.Dimmed);
            mask.ApplySample(Motion.Result.Moving);
            mask.ApplySample(Motion.Result.Moving);
            Check("confirmed movement uncovers",hides.Count==1 && !mask.Dimmed);
            mask.ApplySample(Motion.Result.Still);
            mask.Protect();
            mask.ApplySample(Motion.Result.First);
            mask.ApplySample(Motion.Result.First);
            Check("persistent new window uncovers",hides.Count==2 && !mask.Dimmed);
            mask.Protect();
            mask.ApplySample(Motion.Result.Moving);
            mask.SuspendCapture();
            mask.SuspendCapture();
            Check("interruption preserves mask",hides.Count==2 && mask.Dimmed);
            mask.Wake(DisplayState.InUse);
            Check("explicit wake during interruption",hides.Count==3 && !mask.Dimmed);
        }
    }
    delegate bool VisitWindow(IntPtr h,IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnumWindows(VisitWindow visit,IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetActiveWindow();
    static string Order(IntPtr menu,IntPtr bar,IntPtr mask) {
        string order="";
        EnumWindows(delegate(IntPtr h,IntPtr unused) {
            if(h==menu) order+="M";
            if(h==bar) order+="B";
            if(h==mask) order+="L";
            return order.Length<3;
        },IntPtr.Zero);
        return order;
    }
    static void TestTaskbarOrder() {
        // Three offscreen topmost windows stand in for the mask, taskbar and a menu.
        var desktop=System.Windows.Forms.SystemInformation.VirtualScreen;
        var panel=new Rectangle(desktop.Left-512,desktop.Top-512,160,120);
        var display=new DisplayInfo {Bounds=panel};
        foreach(int opacity in new[]{0,85}) {
            using(var mask=new DisplayGuard(display,new Preferences {ShadeOpacity=opacity},2))
            using(var bar=new DisplayGuard(display,new Preferences(),2))
            using(var menu=new DisplayGuard(display,new Preferences(),2)) {
                var active=GetActiveWindow();
                mask.Protect();
                Check("creation and first show preserve focus "+opacity,active==GetActiveWindow());
                var hides=new HideCounter(mask);
                var status=mask.Status;
                bar.Protect();
                menu.Protect();
                Check("taskbar raised above mask "+opacity,Order(menu.Handle,bar.Handle,mask.Handle)=="MBL");
                Check("other topmost windows are not taskbars "+opacity,!OledTaskbar.VisibleOn(menu.Handle,panel));
                active=GetActiveWindow();
                DisplayGuard.RestoreAboveTaskbar(mask.Handle,bar.Handle);
                Check("layer above taskbar but below menu "+opacity,Order(menu.Handle,bar.Handle,mask.Handle)=="MLB");
                Check("reorder preserves protection and focus "+opacity,mask.Dimmed && mask.Bounds==panel &&
                    mask.Status==status && active==GetActiveWindow() && hides.Count==0);
            }
        }
    }
    static void TestPointerShade() {
        var desktop=SystemInformation.VirtualScreen;
        var display=new DisplayInfo {Bounds=new Rectangle(desktop.Left-512,desktop.Top-512,96,96)};
        using(var pointer=new DimmedPointer()) {
            pointer.Create(Cursors.Arrow.Handle,85);
            pointer.Create(IntPtr.Zero,85);
            Check("hidden pointer stays hidden",pointer.Handle==IntPtr.Zero);
            pointer.Create(Cursors.Arrow.Handle,0);
            Check("blackout has no pointer",pointer.Handle==IntPtr.Zero);
        }
        foreach(int opacity in Preferences.ShadeLevels) {
            using(var mask=new DisplayGuard(display,new Preferences {ShadeOpacity=opacity},1)) {
                var active=GetActiveWindow();
                Check("single display accepts pointer without activation "+opacity,
                    mask.Enabled && mask.Protect() && active==GetActiveWindow());
                mask.Wake(DisplayState.InUse);
                Check("single display releases mask "+opacity,!mask.Dimmed && !mask.Protected);
            }
            foreach(var source in new[]{Cursors.Arrow,Cursors.IBeam,Cursors.Hand}) {
                var pointer=new DimmedPointer();
                using(pointer) {
                    pointer.Create(source.Handle,opacity);
                    Check("private cursor "+source+" "+opacity,pointer.Handle!=IntPtr.Zero && pointer.Handle!=source.Handle);
                    var copy=new Cursor(pointer.Handle);
                    Check("cursor hotspot "+source+" "+opacity,copy.HotSpot==source.HotSpot);
                    using(var before=DimmedPointer.Render(source.Handle,source.Size,Color.Black))
                    using(var after=DimmedPointer.Render(copy.Handle,source.Size,Color.Black))
                    using(var light=DimmedPointer.Render(copy.Handle,source.Size,Color.White)) {
                        int difference=0,transparent=0,covered=0;
                        for(int y=0;y<before.Height;y++) for(int x=0;x<before.Width;x++) {
                            int expected=before.GetPixel(x,y).R*(100-opacity)/100;
                            int actual=after.GetPixel(x,y).R;
                            difference=Math.Max(difference,Math.Abs(expected-actual));
                            if(light.GetPixel(x,y).R==255 && actual==0) transparent++;
                            if(light.GetPixel(x,y).R<255) covered++;
                        }
                        Check("dimmed pixels and transparent background "+source+" "+opacity+" error "+difference,
                            difference<=2 && transparent>0 && covered>0);
                    }
                }
                Check("cursor released "+source+" "+opacity,pointer.Handle==IntPtr.Zero);
            }
        }
    }
    static void TestShade() {
        var desktop=System.Windows.Forms.SystemInformation.VirtualScreen;
        var panel=new Rectangle(desktop.Left-512,desktop.Top-512,96,96);
        var display=new DisplayInfo {Bounds=panel};
        var settings=new Preferences {PointerDelayMs=400};
        foreach(int opacity in Preferences.ShadeLevels) {
            settings.ShadeOpacity=opacity;
            using(var mask=new DisplayGuard(display,settings,2)) {
                mask.ApplySample(Motion.Result.Still);
                mask.Protect();
                Check("layer displayed "+opacity,mask.Dimmed && mask.Bounds==panel &&
                    Math.Abs(mask.Opacity-opacity/100.0)<0.005 && mask.Status==Guard.ModeLabel(opacity));
                var handle=mask.Handle;
                Ui.Use("en");
                Check("live language change keeps layer "+opacity,mask.Status=="Black overlay "+opacity+"%" &&
                    mask.Dimmed && mask.Handle==handle);
                Ui.Use("ru");
                Check("passive shade opts out of fullscreen "+opacity,!mask.Enabled &&
                    GetProp(handle,"NonRudeHWND")==new IntPtr(1));
                Check("own foreground does not wake layer "+opacity,
                    mask.CheckForeground(handle,panel,desktop.Location,false,0) && mask.Dimmed);
                Check("other foreground on panel wakes "+opacity,
                    !mask.CheckForeground(new IntPtr(1),panel,desktop.Location,false,0) && !mask.WaitingForPointer);
                bool ok=true;
                for(int i=0;i<40;i++) {
                    long now=500*i;
                    if(mask.CheckPointer(panel.Location,desktop,false,now) || mask.Dimmed ||
                        !mask.Protected || !mask.WaitingForPointer) ok=false;
                    if(!mask.CheckPointer(desktop.Location,desktop,false,now+399) ||
                        !mask.Dimmed || mask.Handle!=handle) ok=false;
                }
                Check("immediate hide and restore on 40 brief visits "+opacity,ok);
                mask.CheckPointer(panel.Location,desktop,false,21000);
                Check("layer commits long visit "+opacity,!mask.CheckPointer(desktop.Location,desktop,false,21400)
                    && !mask.WaitingForPointer && !mask.Dimmed);
                mask.Wake(DisplayState.InUse);
                mask.CheckPointer(desktop.Location,desktop,false,21500);
                Check("no stale layer on exit "+opacity,!mask.Dimmed && !mask.Protected);
                mask.Protect();
                mask.CheckPointer(panel.Location,desktop,false,22000);
                Check("click cancels layer return "+opacity,!mask.CheckPointer(panel.Location,desktop,true,22010) && !mask.WaitingForPointer);
                mask.Wake(DisplayState.InUse);
                mask.Protect();
                mask.ApplySample(Motion.Result.Moving);
                mask.ApplySample(Motion.Result.Moving);
                Check("movement uncovers layer "+opacity,!mask.Dimmed && !mask.Protected);
            }
        }
    }
    static ToolStripMenuItem Option(ToolStripItemCollection items,string text) {
        foreach(ToolStripItem item in items)
            if(item.Text==text && item is ToolStripMenuItem) return (ToolStripMenuItem)item;
        throw new Exception("Missing menu option "+text);
    }
    static void TestLanguages() {
        var ru=new CultureInfo("ru-RU");
        var en=new CultureInfo("en-US");
        Check("Windows UI language",Ui.Resolve("auto",ru)=="ru" && Ui.Resolve("auto",en)=="en");
        Check("English fallback",Ui.Resolve("auto",new CultureInfo("de-DE"))=="en");
        Check("manual language overrides Windows",Ui.Resolve("en",ru)=="en" && Ui.Resolve("ru",en)=="ru");
        string file=Path.Combine(Path.GetTempPath(),"OLED-"+Guid.NewGuid().ToString("N")+".ini");
        try {
            File.WriteAllText(file,"Language=unknown\nDelaySeconds=10\nPointerDelayMs=400\nShadeOpacity=85");
            var prefs=Preferences.Read(file);
            Check("unknown language follows Windows",prefs.Language=="auto");
            prefs.Language="ru";
            using(var app=new Guard(prefs,file)) {
                var items=app.TrayMenu.Items;
                var languages=Option(items,"Language / Язык").DropDownItems;
                Check("Russian menu",Option(languages,"Русский").Checked && Option(items,"Активно").Checked);
                Option(languages,"English").PerformClick();
                Check("English selected",Option(languages,"English").Checked && !Option(languages,"Русский").Checked);
                Check("English delay menu",Option(Option(items,"Delay · 10 s").DropDownItems,"10 s").Checked);
                Check("English mode menu",Option(Option(items,"Protection mode · Black overlay 85%").DropDownItems,"Black overlay 85%").Checked);
                Check("English pointer menu",Option(Option(items,"Pointer grace period · 400 ms").DropDownItems,"400 ms").Checked);
                Check("English updates",Option(Option(items,"Updates · "+Release.Current).DropDownItems,"Check automatically").Checked &&
                    Release.SetupArgs.Contains("/LANG=en"));
                Check("English countdown",Guard.Countdown(60,1.1)=="Dimming in 00:59");
                var saved=Preferences.Read(file);
                Check("language persists without changing protection",saved.Language=="en" && saved.Delay==10 &&
                    saved.PointerDelayMs==400 && saved.ShadeOpacity==85 && saved.Selected.Contains("Internal"));
                Option(languages,"Русский").PerformClick();
                Check("return to Russian",Option(items,"Активно").Checked && Preferences.Read(file).Language=="ru" &&
                    Release.SetupArgs.Contains("/LANG=ru"));
                Option(languages,"Как в Windows").PerformClick();
                Check("return to Windows language",Preferences.Read(file).Language=="auto" &&
                    Ui.Language==Ui.Resolve("auto",CultureInfo.CurrentUICulture));
            }
        } finally {Ui.Use("ru");if(File.Exists(file)) File.Delete(file);}
    }
    [STAThread]
    static void Main() {
        Ui.Use("ru");
        TestEdition();
        TestLanguages();
        TestUpdates();
        TestCoveredDisplay();
        TestTaskbarOrder();
        TestPointerShade();
        TestShade();
        Check("internal laptop connection",InternalDisplay.Embedded(0x80000000) && InternalDisplay.Embedded(11));
        Check("exclude HDMI and external DP",!InternalDisplay.Embedded(5) && !InternalDisplay.Embedded(10));
        var testFolder=Path.Combine(Path.GetTempPath(),"OLED-Guard-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testFolder);
        try {
            var toggle=new Startup(testFolder,Path.Combine(testFolder,Edition.Portable?"OLED-Guard-Portable.exe":"OLED-Guard.exe"));
            Check("no shortcut initially",!toggle.Registered);
            toggle.Set(true);
            Check("enable login",toggle.Registered);
            Check("separate startup shortcuts",File.Exists(Path.Combine(testFolder,
                Edition.Portable?"OLED Guard Portable.lnk":"OLED Guard.lnk")));
            toggle.Set(false);
            Check("disable login",!toggle.Registered);
        } finally {Directory.Delete(testFolder);}
        string prefs=Path.Combine(Path.GetTempPath(),"OLED-"+Guid.NewGuid().ToString("N")+".ini");
        try {
            Check("initial delay",Preferences.Read(prefs).Delay==180 && Preferences.Read(prefs,true).Delay==10);
            File.WriteAllText(prefs,"DelaySeconds=60\nPaused=True\nAutoHide=False\n");
            var saved=Preferences.Read(prefs,true);
            Check("default cursor delay for older configurations",saved.PointerDelayMs==500);
            foreach(int ms in new[]{100,200,400,500,1000}) {
                saved.PointerDelayMs=ms;
                saved.Save(prefs);
                var restored=Preferences.Read(prefs);
                Check("cursor delay persists "+ms,restored.PointerDelayMs==ms && restored.Delay==60);
            }
            File.WriteAllText(prefs,"PointerDelayMs=0\nBrightness=15\nDelaySeconds=60");
            var migrated=Preferences.Read(prefs);
            Check("legacy level migrates to shade",migrated.PointerDelayMs==500 &&
                migrated.ShadeOpacity==85 && migrated.Delay==60);
            migrated.Save(prefs);
            Check("only opacity saved",!File.ReadAllText(prefs).Contains("Brightness=") &&
                Preferences.Read(prefs).ShadeOpacity==85);
            Check("old configuration retains black mode",saved.ShadeOpacity==0);
            File.WriteAllText(prefs,"ShadeOpacity=70\nBrightness=15");
            Check("explicit opacity takes precedence",Preferences.Read(prefs).ShadeOpacity==70);
            File.WriteAllText(prefs,"Brightness=15\nShadeOpacity=0");
            Check("explicit black takes precedence",Preferences.Read(prefs).ShadeOpacity==0);
            File.WriteAllText(prefs,"ShadeOpacity=101");
            Check("reject unknown mode",Preferences.Read(prefs).ShadeOpacity==0);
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
        var edge=new Point(-1,300);
        var pointerSettings=new Preferences();
        var visit=new PointerVisit(pointerSettings);
        Check("five cursor delays",String.Join(",",Preferences.PointerDelays)=="100,200,400,500,1000");
        foreach(int ms in Preferences.PointerDelays) {
            pointerSettings.PointerDelayMs=ms;
            visit.Enter(100);
            Check("short visit stays protected "+ms,!visit.Ready(panel,edge,other,false,99+ms) && visit.Pending);
            Check("wake at threshold "+ms,!visit.Ready(panel,edge,other,false,100+ms) && !visit.Pending);
            Check("exit resets cursor delay "+ms,visit.Ready(panel,cursor,other,false,101+ms) && !visit.Pending);
        }
        pointerSettings.PointerDelayMs=400;
        Check("no new mask on brief entry",!visit.Ready(panel,edge,other,false,100) && visit.Pending);
        Check("movement within grace",!visit.Ready(panel,new Point(-100,400),other,false,330) && visit.Pending);
        Check("brief crossing keeps timer",visit.Ready(panel,cursor,other,false,390) && !visit.Pending);
        Check("new visit gets own grace",!visit.Ready(panel,edge,other,false,800) && visit.Pending);
        Check("399ms stays covered",!visit.Ready(panel,edge,other,false,1199) && visit.Pending);
        Check("400ms wakes",!visit.Ready(panel,edge,other,false,1200) && !visit.Pending);
        Check("remaining on panel keeps it awake",!visit.Ready(panel,edge,other,false,2500) && !visit.Pending);
        visit.Leave();
        visit.Enter(3000);
        visit.Enter(3350);
        Check("mouse moves do not extend grace",!visit.Ready(panel,edge,other,false,3401) && !visit.Pending);
        visit.Leave();
        visit.Ready(panel,edge,other,false,4000);
        Check("button bypasses grace",!visit.Ready(panel,edge,other,true,4001) && !visit.Pending);
        visit.Ready(panel,edge,other,false,4100);
        Check("focus bypasses grace",!visit.Ready(panel,edge,panel,false,4101) && !visit.Pending);
        Check("unknown focus fails open",!visit.Ready(panel,edge,Rectangle.Empty,false,4200) && !visit.Pending);
        Check("overlay focus alone keeps cover",visit.Ready(panel,cursor,panel,false,4201,true));
        Check("pointer grace under overlay",!visit.Ready(panel,edge,panel,false,4202,true) && visit.Pending);
        Check("pointer wakes under overlay",!visit.Ready(panel,edge,panel,false,4602,true) && !visit.Pending);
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
