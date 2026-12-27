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
        using(var mask=new DisplayGuard(display,new Preferences {Delay=180},2,new FakeBrightness().Panel)) {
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
    // Deterministic clock. The simulated panel echoes a command but ignores
    // its physical effect if a previous transition hasn't finished.
    sealed class FakeBrightness : IBrightnessDevice {
        internal int Value=70,Output=70,Writes,Duration,ReadFailures;
        internal long Time,Finished=-5000,IgnoreUntil;
        internal bool Fail,Violation;
        internal Action DuringSet;
        internal readonly BrightnessQueue Queue;
        internal readonly PanelBrightness Panel;
        internal FakeBrightness() {
            Queue=new BrightnessQueue(()=>Time);
            Panel=new PanelBrightness(Queue,this);
        }
        public int Read() {
            if(ReadFailures>0) {ReadFailures--;throw new IOException();}
            return Value;
        }
        public void Set(int value) {
            var gap=Time-Finished;
            if(gap<1200) Violation=true;
            Writes++;
            if(DuringSet!=null) DuringSet();
            Time+=Duration;
            Finished=Time;
            if(Fail) throw new IOException();
            if(gap>=1100 && Time>=IgnoreUntil) Output=value;
            Value=value;
        }
        internal void Advance(int ms=1200) {
            Time+=ms;
            Queue.Pump();
        }
        internal void Settle() {Queue.Pump();Advance();}
    }
    static void TestBrightness() {
        const string path=@"\\?\DISPLAY#Panel#4&A&UID12#{guid}";
        Check("exact WMI path",WmiBrightness.Matches(path,@"DISPLAY\PANEL\4&A&UID12_0"));
        Check("other connector excluded",!WmiBrightness.Matches(path,@"DISPLAY\PANEL\4&A&UID123_0"));
        Check("invalid path excluded",!WmiBrightness.Matches(null,"") && !WmiBrightness.Matches("x","x"));
        var settings=new Preferences {Delay=60,Brightness=15};
        var d=new FakeBrightness();
        using(var mask=new DisplayGuard(new DisplayInfo(),settings,3,d.Panel)) {
            mask.ApplySample(Motion.Result.Still);
            mask.ApplySample(Motion.Result.Still);
            Check("no early dim",!mask.Protected && d.Writes==0);
            mask.Protect();
            Check("producer only submits target",d.Writes==0 && mask.Protected && !mask.Dimmed);
            d.Settle();
            Check("dim without a black window",mask.Dimmed && !mask.Visible && d.Value==15);
            mask.ApplySample(Motion.Result.Moving);
            mask.ApplySample(Motion.Result.Still);
            mask.SuspendCapture();
            Check("flash and interruption preserve brightness",d.Writes==1 && d.Value==15);
            mask.HandleOverlay(OverlayProbe.State.Activity);
            d.Settle();
            Check("cursor layer restores brightness",!mask.Protected && d.Value==70 && d.Writes==2);
            mask.ApplySample(Motion.Result.Still);
            mask.Protect();
            d.Queue.Pump();
            mask.ApplySample(Motion.Result.Moving);
            mask.ApplySample(Motion.Result.Moving);
            d.Advance(1199);
            Check("motion restore waits for interval",d.Value==15 && !mask.Protected);
            d.Advance(1);d.Advance();
            Check("motion restores brightness",d.Value==70 && !mask.Protected);
            mask.Protect();d.Queue.Pump();
            d.Value=39;
            mask.Wake("input");d.Advance();
            Check("manual change wins",d.Value==39 && !mask.Protected);
            Check("manual change drops pending command",!d.Queue.Pending && d.Panel.TakeError()=="Яркость изменена");
            d.Value=8;
            int writes=d.Writes;
            mask.Protect();d.Settle();
            mask.Wake("input");d.Settle();
            Check("never brighten a dimmer display",d.Value==8 && writes==d.Writes);
            d.Value=45;
            d.Fail=true;
            mask.Protect();d.Settle();d.Advance();d.Advance();
            mask.Tick();d.Settle();
            Check("failed writes are bounded",d.Writes==writes+3 && !d.Violation);
            Check("no black fallback on WMI failure",!mask.Visible && !mask.Protected && d.Value==45);
            d.Fail=false;
            mask.Protect();d.Queue.Pump();
            Check("read current value at each dim",d.Value==15);
        }
        d.Advance(1199);
        Check("dispose respects interval",d.Value==15);
        d.Advance(1);d.Advance();
        Check("dispose restores on exit or pause",d.Value==45 && !d.Queue.Pending && !d.Violation);
    }
    static void TestPointerBrightness() {
        var panel=new Rectangle(-800,0,800,600);
        var other=new Rectangle(0,0,800,600);
        var inside=panel.Location;
        var outside=other.Location;
        var settings=new Preferences {Delay=60,Brightness=15,PointerDelayMs=400};
        var d=new FakeBrightness();
        using(var mask=new DisplayGuard(new DisplayInfo {Bounds=panel},settings,2,d.Panel)) {
            Func<Point,bool> move=delegate(Point mouse) {
                bool ready=mask.CheckPointer(mouse,other,false,d.Time);
                d.Queue.Pump();
                return ready;
            };
            mask.ApplySample(Motion.Result.Still);
            mask.Protect();d.Settle();
            Check("hover brightens when queue free",!move(inside) && mask.WaitingForPointer &&
                !mask.Dimmed && mask.Protected && d.Value==70);
            d.Time+=200;move(inside);
            Check("hover movement does not rewrite brightness",d.Writes==2);
            d.Time+=199;
            Check("exit at 399ms submits dim",move(outside) && !mask.Dimmed && d.Value==70);
            d.Advance(800);
            Check("no early dim",d.Value==70);
            d.Advance(1);
            Check("one direct lowering",d.Value==15 && d.Output==15 && d.Writes==3);
            d.Time+=100;move(inside);
            d.Time+=60;move(outside);
            d.Advance(1040);
            Check("no late brighten after short visit",mask.Dimmed && d.Writes==3 && d.Output==15);
            mask.ApplySample(Motion.Result.Still);
            Check("no new delay after crossing",mask.Dimmed && mask.Status=="Яркость 15%");
            move(inside);d.Time+=400;
            Check("exit at deadline commits visit",!move(outside) && !mask.WaitingForPointer && d.Value==70);
            mask.Wake("input");d.Advance();
            Check("committing visit does not flash",!mask.Protected && d.Value==70 && d.Writes==4);
            mask.Protect();d.Queue.Pump();
            d.Time+=100;move(inside);
            Check("click commits visit",!mask.CheckPointer(inside,other,true,++d.Time) && !mask.WaitingForPointer);
            mask.Wake("input");move(outside);d.Advance();d.Advance();
            Check("no dim on exit after click",d.Value==70 && !mask.Protected);
            mask.Protect();d.Settle();
            move(inside);
            Check("focus commits visit",!mask.CheckPointer(outside,panel,false,++d.Time) && !mask.WaitingForPointer);
            mask.Wake("input");d.Advance();
            Check("no dim on focus",d.Value==70);
            mask.Protect();d.Settle();
            move(inside);d.Value=45;
            d.Time+=50;move(outside);d.Advance();
            Check("manual level wins on early exit",!mask.Protected && d.Value==45);
            mask.Tick();
            mask.Protect();d.Settle();move(inside);
            Check("fresh original level after manual change",d.Value==45 && !mask.Dimmed);
        }
        d.Advance();
        Check("exit during preview keeps normal level",d.Value==45 && !d.Violation && !d.Queue.Pending);
    }
    static void TestCountdownBoundary() {
        var panel=new Rectangle(-800,0,800,600);
        var other=new Rectangle(0,0,800,600);
        var settings=new Preferences {Delay=10,Brightness=15,PointerDelayMs=400};
        var d=new FakeBrightness();
        using(var mask=new DisplayGuard(new DisplayInfo {Bounds=panel},settings,2,d.Panel)) {
            mask.ApplySample(Motion.Result.Still);
            mask.CheckPointer(panel.Location,other,false,d.Time=9700);
            mask.CheckPointer(other.Location,other,false,d.Time=9900);
            // Model a display that echoes the first request during a transition.
            d.IgnoreUntil=11000;
            d.Time=10000;mask.Protect();d.Queue.Pump();
            Check("countdown queues dim after recent exit",d.Writes==0 && !mask.Dimmed && d.Panel.Pending);
            d.Advance(1099);
            Check("wait from actual pointer exit",d.Writes==0);
            d.Advance(1);d.Advance();
            Check("countdown dim reaches panel once",d.Writes==1 && d.Output==15 && mask.Dimmed);
        }
        d=new FakeBrightness();
        using(var mask=new DisplayGuard(new DisplayInfo {Bounds=panel},settings,2,d.Panel)) {
            mask.ApplySample(Motion.Result.Still);
            d.Time=10000;d.IgnoreUntil=10100;
            mask.Protect();d.Queue.Pump();
            Check("simulated early acknowledgement",d.Value==15 && d.Output==70);
            mask.CheckPointer(panel.Location,other,false,d.Time=10020);
            mask.CheckPointer(other.Location,other,false,d.Time=10150);
            d.Advance(1050);
            Check("overlapping visit invalidates initial acknowledgement",!mask.Dimmed && d.Writes==1);
            d.Advance(150);d.Advance();d.Advance();
            Check("one corrective dim after overlapping visit",d.Writes==2 && d.Output==15 && mask.Dimmed && !d.Violation);
        }
        d=new FakeBrightness();
        using(var mask=new DisplayGuard(new DisplayInfo {Bounds=panel},settings,2,d.Panel)) {
            mask.ApplySample(Motion.Result.Still);
            mask.CheckPointer(panel.Location,other,false,0);
            mask.TrackPointer(other.Location);
            mask.Protect();d.Queue.Pump();
            Check("fast pointer timer records exit before protection",d.Writes==0 && d.Panel.Pending);
            d.Time+=950;
            mask.CheckPointer(panel.Location,other,false,d.Time);
            mask.CheckPointer(other.Location,other,false,d.Time+=100);
            d.Advance(150);
            Check("second brief visit replaces deadline",d.Writes==0 && d.Panel.Pending);
            d.Value=45;d.Advance(1050);
            Check("manual change during quiet period wins",!mask.Protected && d.Writes==0 && d.Value==45);
        }
        d=new FakeBrightness();
        d.Panel.BriefExit();d.Panel.Dim(15);
        var second=new FakeBrightness();
        var secondPanel=new PanelBrightness(d.Queue,second);
        secondPanel.Dim(10);d.Queue.Pump();
        Check("quiet period does not stall another panel",second.Value==10 && d.Writes==0);
        d.Panel.Restore();d.Advance();
        Check("wake cancels deferred initial dim",d.Writes==0 && !d.Queue.Pending);
        d.Panel.Dim(15);d.Queue.Pump();
        d.Panel.Preview(true);d.Panel.BriefExit();d.Panel.Preview(false);
        d.Panel.Restore();d.Advance();d.Advance();
        Check("wake cancels corrective dim",d.Output==70 && d.Writes==2 && !d.Queue.Pending && !d.Violation);
        d.Panel.Dim(15);d.Queue.Pump();
        d.Panel.Preview(true);d.Panel.BriefExit();d.Panel.Preview(false);
        d.Value=48;d.Advance();
        Check("manual change cancels corrective dim",d.Writes==3 && !d.Panel.Active && d.Value==48);
    }
    static void TestRapidPointer() {
        var panel=new Rectangle(-800,0,800,600);
        var other=new Rectangle(0,0,800,600);
        var settings=new Preferences {Delay=10,Brightness=15,PointerDelayMs=400};
        var d=new FakeBrightness();
        using(var mask=new DisplayGuard(new DisplayInfo {Bounds=panel},settings,2,d.Panel)) {
            mask.ApplySample(Motion.Result.Still);
            mask.Protect();d.Settle();
            for(int i=0;i<20;i++) {
                mask.CheckPointer(panel.Location,other,false,d.Time);d.Queue.Pump();
                d.Time+=25;
                mask.CheckPointer(other.Location,other,false,d.Time);d.Queue.Pump();
                d.Time+=30;
            }
            Check("20 crossings cause one brighten",d.Writes==2 && d.Value==70);
            d.Advance(99);
            Check("last exit respects fixed interval",d.Value==70);
            d.Advance(1);
            Check("burst ends in one dim",d.Value==15 && d.Writes==3);
            d.Time+=20;mask.CheckPointer(panel.Location,other,false,d.Time);
            d.Time+=75;mask.CheckPointer(other.Location,other,false,d.Time);
            d.Time+=100;mask.CheckPointer(panel.Location,other,false,d.Time);
            d.Time+=410;
            Check("second visit can commit",!mask.CheckPointer(panel.Location,other,false,d.Time) && !mask.WaitingForPointer);
            mask.Wake("input");d.Advance();d.Advance();
            Check("no delayed dim after committed visit",d.Writes==4 && d.Value==70 && !mask.Protected);
            mask.Protect();d.Settle();
            mask.CheckPointer(panel.Location,other,false,d.Time);d.Queue.Pump();
            d.Time+=100;mask.CheckPointer(other.Location,other,false,d.Time);
            mask.HandleOverlay(OverlayProbe.State.Activity);d.Advance();
            Check("overlay cancels pending return",d.Writes==6 && d.Value==70 && !mask.Protected && !d.Violation);
        }
    }
    static void TestQueue() {
        var d=new FakeBrightness {Duration=170};
        var b=d.Panel;
        b.Dim(15);b.Restore();d.Queue.Pump();
        Check("cancel before dispatch",!d.Queue.Pending && d.Writes==0);
        b.Dim(15);
        d.DuringSet=delegate {
            d.DuringSet=null;
            b.Preview(true);
            d.Queue.Pump();
        };
        d.Queue.Pump();
        Check("no nested writes during WMI call",d.Writes==1 && d.Value==15);
        d.Advance(1199);
        Check("interval starts after completion",d.Writes==1);
        d.Advance(1);
        Check("latest request survives in-flight write",d.Writes==2 && d.Output==70);
        b.Preview(false);b.Preview(true);d.Advance();
        Check("no redundant write at latest target",d.Writes==2 && !b.Pending);
        b.Preview(false);d.Queue.Pump();
        d.Value=70;d.Advance();
        Check("dropped dim retried through queue",d.Output==15 && d.Writes==4);
        d.Value=70;b.Preview(true);
        d.Advance();
        Check("stale read does not suppress reversal",d.Writes==5 && d.Output==70);
        b.Restore();d.Value=15;d.Advance();
        Check("restore checked after wake",!b.Active && d.Value==70 && !d.Violation);
        d.Value=52;d.Advance();
        Check("manual adjustment stops retries",!d.Queue.Pending && d.Value==52);
        b.Dim(15);d.Queue.Pump();b.Restore();
        d.ReadFailures=1;d.Advance();
        Check("restore survives transient read error",b.Pending && d.Value==15);
        d.Advance();d.Advance();
        Check("restore completes after read error",!b.Pending && d.Value==52 && !d.Violation);
        var second=new FakeBrightness();
        var panel2=new PanelBrightness(d.Queue,second);
        b.Dim(15);panel2.Dim(10);d.Queue.Pump();
        Check("one writer across displays",d.Value==15 && second.Writes==0);
        d.Advance(1199);
        Check("second display respects global interval",second.Writes==0);
        d.Advance(1);d.Advance();
        Check("independent targets for separate displays",d.Value==15 && second.Value==10 && !d.Queue.Pending);
        Check("display recreation preserves slot",Object.ReferenceEquals(d.Queue.ForDisplay("panel"),d.Queue.ForDisplay("PANEL")));
        d=new FakeBrightness();b=d.Panel;
        b.Dim(15);d.Settle();
        var random=new Random(7);
        bool ok=true;
        for(int i=0;i<10000;i++) {
            d.Time+=random.Next(1,151);
            bool show=random.Next(2)==0;
            b.Preview(show);
            int before=d.Writes;
            d.Queue.Pump();
            if(d.Writes!=before && d.Output!=(show?70:15)) ok=false;
        }
        b.Preview(false);d.Advance();d.Advance();
        Check("10000 requests respect spacing and last target",ok && !d.Violation && !d.Queue.Pending && d.Output==15);
    }
    [STAThread]
    static void Main() {
        TestUpdates();
        TestCoveredDisplay();
        TestBrightness();
        TestPointerBrightness();
        TestCountdownBoundary();
        TestRapidPointer();
        TestQueue();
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
            Check("default cursor delay for older configurations",saved.PointerDelayMs==500);
            foreach(int ms in new[]{100,200,400,500,1000}) {
                saved.PointerDelayMs=ms;
                saved.Save(prefs);
                var restored=Preferences.Read(prefs);
                Check("cursor delay persists "+ms,restored.PointerDelayMs==ms && restored.Delay==60);
            }
            File.WriteAllText(prefs,"PointerDelayMs=0\nBrightness=15\nDelaySeconds=60");
            var invalidPointer=Preferences.Read(prefs);
            Check("invalid cursor delay isolated",invalidPointer.PointerDelayMs==500 &&
                invalidPointer.Brightness==15 && invalidPointer.Delay==60);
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
