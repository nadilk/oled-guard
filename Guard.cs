using System;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;
using System.Collections.Generic;

internal sealed class Guard : Form {
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point mouse);
    const string InstanceName=@"Local\nadilk.OLED-Guard";
    // Both editions control the same displays, but one must not stop the other.
    static readonly string ExitSignal=InstanceName+(Edition.Portable?".Portable.Exit":".Exit");
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer pointerTimer=new System.Windows.Forms.Timer {Interval=15};
    readonly NotifyIcon tray=new NotifyIcon();
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly ToolStripMenuItem status=new ToolStripMenuItem();
    readonly ToolStripMenuItem active=new ToolStripMenuItem();
    readonly ToolStripMenuItem monitors=new ToolStripMenuItem();
    readonly ToolStripMenuItem delay=new ToolStripMenuItem();
    readonly ToolStripMenuItem pointerDelay=new ToolStripMenuItem {AutoToolTip=false};
    readonly ToolStripLabel pointerHint=new ToolStripLabel {
        AutoToolTip=false,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(4,4,4,4)
    };
    readonly ToolStripMenuItem mode=new ToolStripMenuItem();
    readonly ToolStripMenuItem bars=new ToolStripMenuItem();
    readonly ToolStripMenuItem login=new ToolStripMenuItem();
    readonly ToolStripMenuItem language=new ToolStripMenuItem("Language / Язык");
    readonly ToolStripMenuItem exit=new ToolStripMenuItem();
    readonly Dictionary<string,DisplayGuard> masks=new Dictionary<string,DisplayGuard>();
    readonly Dictionary<string,OledTaskbar> taskbars=new Dictionary<string,OledTaskbar>();
    readonly Dictionary<string,ToolStripMenuItem> states=new Dictionary<string,ToolStripMenuItem>();
    readonly Stopwatch scan=new Stopwatch();
    readonly Preferences preferences;
    readonly string settingsPath;
    internal ContextMenuStrip TrayMenu {get{return menu;}}
    DisplayInfo[] displays=new DisplayInfo[0];
    UpdateMenu updates;
    bool stopping,dirty=true,nativeChanged;
    internal Guard(Preferences settings,string settingsPath) {
        preferences=settings;
        this.settingsPath=settingsPath;
        Ui.Use(settings.Language);
        ShowInTaskbar=false;
        status.Enabled=false;menu.Items.Add(status);menu.Items.Add(new ToolStripSeparator());
        active.Checked=!preferences.Paused;
        active.CheckOnClick=true;
        active.Click+=delegate {
            preferences.Paused=!active.Checked;
            foreach(var d in displays) ConfigureMask(d);
            SavePreferences();RefreshStatus();
        };
        foreach(int value in Preferences.Delays) {
            var item=new ToolStripMenuItem() {Tag=value};
            item.Click+=delegate {
                int seconds=(int)item.Tag;
                if(seconds==preferences.Delay) return;
                preferences.Delay=seconds;
                RefreshDelay();
                foreach(var mask in masks.Values) mask.Wake(DisplayState.Analyzing);
                SavePreferences();RefreshStatus();
            };
            delay.DropDownItems.Add(item);
        }
        foreach(int ms in Preferences.PointerDelays) {
            var item=new ToolStripMenuItem() {Tag=ms};
            item.Click+=delegate {
                if(preferences.PointerDelayMs==(int)item.Tag) return;
                preferences.PointerDelayMs=(int)item.Tag;
                RefreshPointerDelay();
                SavePreferences();
            };
            pointerDelay.DropDownItems.Add(item);
        }
        pointerDelay.DropDownItems.Add(new ToolStripSeparator());
        pointerDelay.DropDownItems.Add(pointerHint);
        AddMode(0);
        mode.DropDownItems.Add(new ToolStripSeparator());
        foreach(int opacity in Preferences.ShadeLevels) AddMode(opacity);
        bars.CheckOnClick=true;
        bars.Checked=preferences.AutoHide;
        bars.Click+=delegate {
            preferences.AutoHide=bars.Checked;
            foreach(var d in displays) ConfigureBar(d);
            SavePreferences();
        };
        monitors.Enabled=false;
        menu.Items.Add(active);menu.Items.Add(monitors);menu.Items.Add(mode);menu.Items.Add(delay);
        menu.Items.Add(pointerDelay);menu.Items.Add(bars);
        menu.Items.Add(new ToolStripSeparator());
        login.Click+=delegate {UpdateLogin(true);};
        menu.Opening+=delegate {RefreshStatus();UpdateLogin(false);};
        menu.Items.Add(login);
        foreach(string code in new[]{"auto","en","ru"}) {
            var option=new ToolStripMenuItem {Tag=code};
            option.Click+=delegate {
                if(preferences.Language==code) return;
                preferences.Language=code;
                Ui.Use(code);
                RefreshLanguage();
                RefreshStatus();
                SavePreferences();
            };
            language.DropDownItems.Add(option);
        }
        menu.Items.Add(language);
        updates=new UpdateMenu(this,tray,menu,preferences,SavePreferences);
        menu.Items.Add(new ToolStripSeparator());
        exit.Click+=delegate {Application.ExitThread();};
        menu.Items.Add(exit);
        RefreshLanguage();
        tray.ContextMenuStrip=menu;
        using(var source=typeof(Guard).Assembly.GetManifestResourceStream("OLED-Guard.ico"))
        using(var icon=new Icon(source,SystemInformation.SmallIconSize))
            tray.Icon=(Icon)icon.Clone();
        timer.Interval=200;
        pointerTimer.Tick+=delegate {
            Point mouse;
            if(!GetCursorPos(out mouse)) return;
            foreach(var mask in masks.Values) {
                try {mask.TrackPointer(mouse);}
                catch {mask.Wake(DisplayState.Waiting);}
            }
            if(menu.Visible) RefreshStatus();
        };
        timer.Tick+=delegate {
            try {Poll();}
            catch {dirty=true;ClearDisplays();SetStatus(Ui.T("Waiting for displays","Ожидание экранов"));}
        };
    }
    void SavePreferences() {
        try {preferences.Save(settingsPath);}
        catch(Exception e) {
            string reason=Edition.Portable?
                Ui.T("Cannot save settings.ini beside the app. Use a writable folder. ",
                    "Не удалось сохранить settings.ini рядом с программой. Выберите папку с правом записи. "):
                Ui.T("Could not save settings. ","Не удалось сохранить настройки. ");
            tray.ShowBalloonTip(4500,Edition.Name,reason+e.Message,ToolTipIcon.Warning);
        }
    }
    void ConfigureMask(DisplayInfo d) {
        DisplayGuard mask;
        if(masks.TryGetValue(d.Id,out mask)) {masks.Remove(d.Id);mask.Dispose();}

        if(active.Checked && preferences.Selected.Contains(d.Id) && EnabledFor(displays.Length,SystemInformation.TerminalServerSession))
            masks.Add(d.Id,new DisplayGuard(d,preferences,displays.Length));
        pointerTimer.Enabled=displays.Length>1 && masks.Count>0;
    }
    void ConfigureBar(DisplayInfo d) {
        OledTaskbar bar;
        if(taskbars.TryGetValue(d.Id,out bar)) {taskbars.Remove(d.Id);bar.Dispose();}
        bool enabled=preferences.HideBar(d.Id);
        if(OledTaskbar.NativeHide(displays.Length,d.Bounds)) {
            if(enabled && !OledTaskbar.ConfigureWindows(true)) nativeChanged=true;
            if(!enabled && nativeChanged) RestoreNative();
        } else if(enabled) {
            bar=new OledTaskbar(d.Bounds,displays.Length);
            taskbars.Add(d.Id,bar);
            bar.Enable(true);
        }
    }
    void RestoreNative() {
        if(nativeChanged) {OledTaskbar.ConfigureWindows(false);nativeChanged=false;}
    }
    void ClearDisplays() {
        pointerTimer.Stop();
        foreach(var item in masks.Values) item.Dispose();
        masks.Clear();
        foreach(var bar in taskbars.Values) bar.Dispose();
        taskbars.Clear();
        RestoreNative();
        displays=new DisplayInfo[0];
    }
    static void ClearItems(ToolStripMenuItem menu) {
        while(menu.DropDownItems.Count>0) {
            var item=menu.DropDownItems[0];menu.DropDownItems.RemoveAt(0);item.Dispose();
        }
    }
    static string DisplayLabel(DisplayInfo d) {
        return d.Name.Replace("&","&&")+(d.Primary?Ui.Primary:"");
    }
    void RefreshLanguage() {
        active.Text=Ui.T("Enabled","Активно");
        monitors.Text=Ui.T("Monitors","Мониторы");
        bars.Text=Ui.T("Hide taskbar","Скрывать панель задач");
        login.Text=Ui.Login;
        exit.Text=Ui.T("Exit","Выход");
        foreach(ToolStripMenuItem item in language.DropDownItems) {
            string code=(string)item.Tag;
            item.Text=code=="auto"?Ui.T("Match Windows","Как в Windows"):code=="ru"?"Русский":"English";
            item.Checked=preferences.Language==code;
        }
        foreach(var d in displays) states[d.Id].Text=DisplayLabel(d);
        foreach(ToolStripMenuItem item in delay.DropDownItems) item.Text=DelayLabel((int)item.Tag);
        foreach(ToolStripItem item in pointerDelay.DropDownItems)
            if(item.Tag is int) item.Text=Ui.Milliseconds((int)item.Tag);
        foreach(ToolStripItem item in mode.DropDownItems)
            if(item.Tag is int) item.Text=ModeLabel((int)item.Tag);
        RefreshDelay();
        RefreshPointerDelay();
        RefreshMode();
        updates.RefreshLanguage();
    }
    void RefreshDelay() {
        delay.Text=Ui.T("Delay · ","Задержка · ")+DelayLabel(preferences.Delay);
        foreach(ToolStripMenuItem item in delay.DropDownItems) item.Checked=(int)item.Tag==preferences.Delay;
    }
    void RefreshPointerDelay() {
        pointerDelay.Text=Ui.T("Pointer grace period · ","Защита от случ. сраб. · ")+Ui.Milliseconds(preferences.PointerDelayMs);
        foreach(ToolStripItem item in pointerDelay.DropDownItems) {
            var option=item as ToolStripMenuItem;
            if(option!=null) option.Checked=(int)option.Tag==preferences.PointerDelayMs;
        }
    }
    internal static string ModeLabel(int value) {
        return value==0?Ui.T("Full blackout","Полное затемнение"):Ui.T("Black overlay ","Чёрный слой ")+value+"%";
    }
    void AddMode(int value) {
        var item=new ToolStripMenuItem() {Tag=value};
        item.Click+=delegate {
            if(value==preferences.ShadeOpacity) return;
            preferences.ShadeOpacity=value;
            // Recreate the windows with the input style of the selected mode.
            foreach(var display in displays) ConfigureMask(display);
            RefreshMode();
            SavePreferences();RefreshStatus();
        };
        mode.DropDownItems.Add(item);
    }
    void RefreshMode() {
        mode.Text=Ui.T("Protection mode · ","Режим защиты · ")+ModeLabel(preferences.ShadeOpacity);
        pointerHint.Text=Ui.T("If the pointer leaves sooner,\nthe timer won’t reset.\n","Если курсор уйдёт раньше,\nтаймер не сбросится.\n")+
            (preferences.ShadeOpacity>0?Ui.T("The overlay returns.","Слой появится снова."):Ui.T("The screen stays black.","Экран останется чёрным."));
        foreach(ToolStripItem item in mode.DropDownItems) {
            var option=item as ToolStripMenuItem;
            if(option!=null) option.Checked=(int)option.Tag==preferences.ShadeOpacity;
        }
    }
    void AddDisplay(DisplayInfo d) {
        string name=DisplayLabel(d);
        var item=new ToolStripMenuItem(name) {CheckOnClick=true,Checked=preferences.Selected.Contains(d.Id)};
        item.Click+=delegate {
            if(item.Checked) preferences.Selected.Add(d.Id); else preferences.Selected.Remove(d.Id);
            ConfigureMask(d);ConfigureBar(d);
            SavePreferences();RefreshStatus();
        };
        monitors.DropDownItems.Add(item);
        states.Add(d.Id,item);
        ConfigureMask(d);ConfigureBar(d);
    }
    void Detect() {
        var next=InternalDisplay.List();
        if(next.Length==0 && displays.Length!=0 && OverlayProbe.DesktopUnavailable()) return;
        scan.Restart();
        if(next.Length==displays.Length && Array.TrueForAll(next,d=>Array.Exists(displays,d.Same))) {dirty=false;return;}
        if(menu.Visible) menu.Close();
        ClearDisplays();
        states.Clear();ClearItems(monitors);
        displays=next;
        monitors.Enabled=next.Length!=0;
        foreach(var d in displays) AddDisplay(d);
        dirty=false;
    }
    void Poll() {
        if(OverlayProbe.DesktopUnavailable()) {
            foreach(var mask in masks.Values) mask.SuspendCapture();
            RefreshStatus();
            return;
        }
        if(dirty || !scan.IsRunning || scan.ElapsedMilliseconds>=(displays.Length==0?2000:10000)) Detect();
        bool covered=false,waiting=false;
        foreach(var mask in masks.Values) {
            try {mask.Tick();}
            catch {mask.Wake(DisplayState.Waiting);}
            covered|=mask.Protected;
            waiting|=mask.WaitingForPointer;
        }
        int interval=waiting?40:covered?80:200;
        if(timer.Interval!=interval) timer.Interval=interval;
        RefreshStatus();
    }
    void SetStatus(string text) {
        if(status.Text==text) return;
        status.Text=text;
        tray.Text=Edition.Name+" · "+text;
    }
    void RefreshStatus() {
        int selected=0,covered=0;
        string message=null;
        foreach(var d in displays) {
            DisplayGuard mask;
            string state="";
            if(preferences.Selected.Contains(d.Id)) {
                selected++;
                state=!active.Checked?Ui.Paused:
                    masks.TryGetValue(d.Id,out mask)?mask.Status:Ui.Waiting;
                message=state;
            }
            if(states[d.Id].ToolTipText!=state) states[d.Id].ToolTipText=state;
        }
        foreach(var mask in masks.Values) if(mask.Dimmed) covered++;
        SetStatus(!active.Checked?Ui.Paused:displays.Length==0?Ui.T("No displays available","Нет доступных экранов"):
            selected==0?Ui.T("No displays selected","Экраны не выбраны"):selected==1?message:String.Format(Ui.T("{0} of {1} displays dimmed","Затемнено экранов {0} из {1}"),covered,selected));
    }
    protected override void WndProc(ref Message m) {
        if((m.Msg==0x007e || m.Msg==0x0218) && !stopping && IsHandleCreated) {
            dirty=true;
            foreach(var mask in masks.Values) {
                if(m.Msg==0x007e) mask.SuspendCapture();
                else mask.Wake(DisplayState.PowerChanged);
            }
            foreach(var bar in taskbars.Values) bar.Reset();
        }
        base.WndProc(ref m);
    }
    protected override void Dispose(bool disposing) {
        if(disposing && !stopping) {
            stopping=true;
            timer.Dispose();updates.Dispose();ClearDisplays();pointerTimer.Dispose();
            tray.Visible=false;
            var icon=tray.Icon;tray.Dispose();if(icon!=null) icon.Dispose();menu.Dispose();
        }
        base.Dispose(disposing);
    }
    internal static bool EnabledFor(int monitorCount,bool remote) {
        return monitorCount>0 && !remote;
    }
    internal static bool MayCover(Rectangle oled, Point mouse, Rectangle active,bool overlayFocus=false) {
        return !oled.IsEmpty && !active.IsEmpty && !oled.Contains(mouse) && (oled!=active || overlayFocus);
    }
    internal static string Countdown(int seconds,double elapsedSeconds) {
        int remain=Math.Max(0,(int)Math.Ceiling(seconds-elapsedSeconds));
        return remain==0 ? Ui.T("Checking before dimming","Проверка перед затемнением") :
            String.Format(Ui.T("Dimming in {0:00}:{1:00}","До затемнения {0:00}:{1:00}"),remain/60,remain%60);
    }
    internal static string DelayLabel(int value) {
        return value<60 ? value+Ui.T(" s"," с") : value/60+Ui.T(" min"," мин");
    }
    void UpdateLogin(bool toggle) {
        try {
            var startup=new Startup();
            if(toggle) startup.Set(!startup.Registered);
            login.Checked=startup.Registered;
            bool blocked=login.Checked && startup.DisabledByWindows;
            login.Text=blocked?Ui.T("Startup disabled in Windows","Запуск при входе отключён в Windows"):Ui.Login;
            if(blocked && toggle) tray.ShowBalloonTip(5000,Edition.Name,
                Ui.T("Enable "+Edition.Name+" in Windows Settings → Apps → Startup.","Разреши запуск в параметрах Windows → Приложения → Автозагрузка."),ToolTipIcon.Info);
        } catch(Exception e) {
            if(toggle) tray.ShowBalloonTip(5000,Edition.Name,e.Message,ToolTipIcon.Warning);
        }
    }
    static void RequestExit() {
        EventWaitHandle signal;
        if(!EventWaitHandle.TryOpenExisting(ExitSignal,out signal)) return;
        using(signal) signal.Set();
        Mutex running;
        if(!Mutex.TryOpenExisting(InstanceName,out running)) return;
        using(running) {
            try { if(!running.WaitOne(6000)) { Environment.ExitCode=2;return; } }
            catch(AbandonedMutexException) {}
            running.ReleaseMutex();
        }
    }
    [STAThread] static void Main(string[] args) {
        if(Array.IndexOf(args,"--exit")>=0) {RequestExit();return;}
        if(Array.IndexOf(args,"--startup-on")>=0 || Array.IndexOf(args,"--startup-off")>=0) {
            try {new Startup().Set(Array.IndexOf(args,"--startup-on")>=0);}
            catch(Exception) {Environment.ExitCode=1;}
            return;
        }
        int pid;
        if(args.Length==2 && args[0]=="--restart" && int.TryParse(args[1],out pid)) {
            try {using(var previous=Process.GetProcessById(pid)) previous.WaitForExit(8000);}
            catch(ArgumentException) {}
        }
        if(!SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var settings=Preferences.Read(Preferences.FilePath,Array.IndexOf(args,"--quick")>=0);
        if(Array.IndexOf(args,"--check")>=0 || Array.IndexOf(args,"--check-updates")>=0)
            Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput(),
                new System.Text.UTF8Encoding(false)) {AutoFlush=true});
        if(Array.IndexOf(args,"--check-updates")>=0) {
            Ui.Use(settings.Language);
            try {Console.WriteLine(Release.Latest().Version);}
            catch(Exception e) {Console.WriteLine(e.Message);Environment.ExitCode=1;}
            return;
        }
        using(var app=new Guard(settings,Preferences.FilePath)) {
            var handle=app.Handle;
            if(Array.IndexOf(args,"--check")>=0) {
                Console.WriteLine(Edition.Name+Ui.T(" {0}, active {1}, updates {2}"," {0}, защита {1}, обновления {2}"),Release.Current,Ui.YesNo(app.active.Checked),Ui.YesNo(app.preferences.CheckUpdates));
                Console.WriteLine(ModeLabel(app.preferences.ShadeOpacity));
                Console.WriteLine(app.pointerDelay.Text);
                foreach(var d in InternalDisplay.List()) {
                    var p=app.preferences;
                    Console.WriteLine(Ui.T("{0} {1}, dim {2}, delay {3} s, auto-hide {4}","{0} {1}, затемнение {2}, задержка {3} с, автоскрытие {4}"),
                        d.Name,d.Bounds,Ui.YesNo(p.Selected.Contains(d.Id)),p.Delay,Ui.YesNo(p.HideBar(d.Id)));
                }
                return;
            }
            bool first;
            using(var mutex=new Mutex(true,InstanceName,out first)) {
                if(!first) return;
                using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,ExitSignal)) {
                    app.timer.Tick+=delegate {if(signal.WaitOne(0)) Application.ExitThread();};
                    app.tray.Visible=true;
                    if(!System.IO.File.Exists(Preferences.FilePath)) app.SavePreferences();
                    app.timer.Start();app.updates.Start();
                    try {Application.Run();}
                    finally {app.Dispose();}
                }
            }
        }
    }
}
