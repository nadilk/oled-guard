using System;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class Guard : Form
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    const string InstanceName=@"Local\nadilk.OLED-Guard";
    const string ExitSignal=InstanceName+".Exit";

    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Stopwatch elapsed = new Stopwatch();
    readonly Stopwatch scan = new Stopwatch();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly ToolStripMenuItem status = new ToolStripMenuItem();
    readonly ToolStripMenuItem pause = new ToolStripMenuItem("Приостановить");
    readonly OledTaskbar taskbar = new OledTaskbar();
    readonly ToolStripMenuItem autoHide = new ToolStripMenuItem("Скрывать панель на OLED");
    readonly ToolStripMenuItem login = new ToolStripMenuItem("Запускать при входе в систему");
    readonly ToolStripMenuItem delayMenu = new ToolStripMenuItem("Задержка");
    Rectangle panel;
    readonly Motion motion = new Motion();
    readonly Stopwatch lastSample = new Stopwatch();
    readonly Stopwatch idle = new Stopwatch();
    readonly Preferences preferences;
    int session;
    bool busy, tracking, stopping, counting, resetCapture;
    int seconds;

    protected override bool ShowWithoutActivation {get {return true;}}
    protected override CreateParams CreateParams {
        get {var p=base.CreateParams; p.ExStyle |= 0x08000080; return p;} // NOACTIVATE | TOOLWINDOW
    }
    internal static bool EnabledFor(int monitorCount,bool remote,bool includeSingle=false) {
        return monitorCount>=(includeSingle?1:2) && !remote;
    }
    internal static Rectangle FindPanel(bool includeSingle=false) {
        var screens=Screen.AllScreens;
        if(!EnabledFor(screens.Length,SystemInformation.TerminalServerSession,includeSingle)) return Rectangle.Empty;
        return InternalDisplay.Find(screens);
    }
    internal static bool MayCover(Rectangle oled, Point mouse, Rectangle active) {
        return !oled.IsEmpty && !active.IsEmpty && !oled.Contains(mouse) && oled!=active;
    }
    bool Available() {
        Point mouse; var focus=GetForegroundWindow();
        return !pause.Checked && focus!=IntPtr.Zero && GetCursorPos(out mouse)
            && MayCover(panel,mouse,Screen.FromHandle(focus).Bounds);
    }
    internal static string Countdown(int seconds,double elapsedSeconds) {
        int remain=Math.Max(0,(int)Math.Ceiling(seconds-elapsedSeconds));
        return remain==0 ? "Проверка перед затемнением" :
            String.Format("До затемнения {0:00}:{1:00}",remain/60,remain%60);
    }
    internal static string DelayLabel(int value) {
        return value<60 ? value+" с" : value/60+" мин";
    }
    void SetStatus(string s) {
        if(status.Text==s) return;
        status.Text=s; tray.Text="OLED Guard · "+s;
    }
    void Wake(string reason) {
        if(tracking) { session++; tracking=false; idle.Restart(); }
        counting=false;
        elapsed.Reset(); lastSample.Reset();
        if(Visible) Hide();
        timer.Interval=200;
        // Avoid creating a new graphics device for every short cursor visit.
        if(!busy && idle.IsRunning && (pause.Checked || panel.IsEmpty || idle.ElapsedMilliseconds>=10000)) {
            idle.Reset();
            busy=true;
            ThreadPool.QueueUserWorkItem(delegate {
                try { motion.Dispose(); }
                finally {
                    try { BeginInvoke((Action)delegate { busy=false; }); }
                    catch(InvalidOperationException) {}
                }
            });
        }
        SetStatus(reason);
    }
    void UpdateGuard() {
        if(pause.Checked) {Wake("Защита приостановлена");return;}
        if(!scan.IsRunning || scan.ElapsedMilliseconds>10000) {
            var next=FindPanel();
            if(panel!=next) Wake("Изменение экранов");
            panel=next; scan.Restart();
        }
        if(panel.IsEmpty) {Wake("Нет отдельного OLED");return;}
        if(!Available()) {Wake("OLED используется");return;}
        if(counting && !Visible) SetStatus(Countdown(seconds,elapsed.Elapsed.TotalSeconds));
        if(busy) {
            if(lastSample.ElapsedMilliseconds>5000) Wake("Захват недоступен");
            return;
        }
        bool due=counting && !Visible && elapsed.Elapsed.TotalSeconds>=seconds;
        if(lastSample.IsRunning && lastSample.ElapsedMilliseconds<(due?250:1950)) return;
        var bounds=panel;
        var mask=Handle;
        bool renew=resetCapture;
        resetCapture=false;
        int token=session;
        tracking=busy=true;
        idle.Reset();
        if(!elapsed.IsRunning) SetStatus("Оценка изображения");
        lastSample.Restart();
        ThreadPool.QueueUserWorkItem(delegate {
            Motion.Result? result=null;
            var priority=Thread.CurrentThread.Priority;
            try {
                Thread.CurrentThread.Priority=ThreadPriority.BelowNormal;
                if(renew) motion.ResetDisplay();
                result=motion.Sample(bounds,token,mask);
            }
            catch(Exception) { /* fail open on secure desktops and graphics resets */ }
            finally {Thread.CurrentThread.Priority=priority;}
            try {
                BeginInvoke((Action)delegate {
                    busy=false;
                    if(stopping) return;
                    try {
                        if(token!=session || !Available()) {Wake(pause.Checked?"Защита приостановлена":"Ожидание экрана");return;}
                        if(!result.HasValue) {Wake("Захват недоступен");lastSample.Restart();return;}
                        ApplySample(result.Value);
                    } catch { Wake("Ожидание экрана");scan.Reset(); }
                });
            } catch(InvalidOperationException) { /* process is exiting */ }
        });
    }
    void ApplySample(Motion.Result result) {
        if(result!=Motion.Result.Still || !elapsed.IsRunning) {
            if(Visible) Hide();
            timer.Interval=200;
            elapsed.Restart();
            counting=result!=Motion.Result.Moving;
            SetStatus(counting ? Countdown(seconds,0) : "Есть движение");
            return;
        }
        if(Visible) return;
        counting=true;
        if(elapsed.Elapsed.TotalSeconds<seconds) {SetStatus(Countdown(seconds,elapsed.Elapsed.TotalSeconds));return;}
        if(FindPanel()!=panel || !Available()) {scan.Reset();Wake("Проверка экрана");return;}
        // The worker must sample the desktop underneath this window, not our black pixels.
        if(!SetWindowDisplayAffinity(Handle,0x11)) {Wake("Нельзя исключить маску");return;}
        Bounds=panel;
        Show();
        Bounds=panel;
        if(Bounds!=panel) {Wake("Проверка размеров");return;}
        timer.Interval=80;
        SetStatus("OLED закрыт");
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if(Visible && panel.Contains(Cursor.Position)) Wake("OLED используется");
    }
    protected override void OnMouseDown(MouseEventArgs e) {Wake("OLED используется");}
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x007e || m.Msg==0x0218) { // display or power change
            resetCapture=true;
            taskbar.Reset();
            scan.Reset();
            if(IsHandleCreated) Wake("Изменение экранов");
        }
        base.WndProc(ref m);
    }
    void SetDelay(int value) {
        seconds=value;
        delayMenu.Text="Задержка "+DelayLabel(value);
        foreach(ToolStripMenuItem item in delayMenu.DropDownItems) item.Checked=(int)item.Tag==seconds;
        Wake(pause.Checked?"Защита приостановлена":"Оценка изображения");
    }
    void SavePreferences() {
        preferences.Delay=seconds;
        preferences.AutoHide=autoHide.Checked;
        preferences.Paused=pause.Checked;
        try { preferences.Save(Preferences.FilePath); }
        catch(Exception e) {
            tray.ShowBalloonTip(4500,"OLED Guard","Не удалось сохранить настройки. "+e.Message,ToolTipIcon.Warning);
        }
    }
    void UpdateLogin(bool toggle) {
        try {
            var startup=new Startup();
            if(toggle) startup.Set(!startup.Registered);
            login.Checked=startup.Registered;
            bool blocked=login.Checked && startup.DisabledByWindows;
            login.Text=blocked?"Запуск при входе отключён в Windows":"Запускать при входе в систему";
            if(blocked && toggle) tray.ShowBalloonTip(5000,"OLED Guard",
                "Разреши запуск в параметрах Windows → Приложения → Автозагрузка.",ToolTipIcon.Info);
        } catch(Exception e) {
            if(toggle) tray.ShowBalloonTip(5000,"OLED Guard",e.Message,ToolTipIcon.Warning);
        }
    }
    Guard(bool quick) {
        preferences=Preferences.Read(Preferences.FilePath,quick);
        AutoScaleMode=AutoScaleMode.None; FormBorderStyle=FormBorderStyle.None;
        BackColor=Color.Black; ShowInTaskbar=false; StartPosition=FormStartPosition.Manual;
        TopMost=true; Text="OLED Guard"; Size=new Size(100,100);
        status.Enabled=false; menu.Items.Add(status); menu.Items.Add(new ToolStripSeparator());
        foreach(int t in Preferences.Delays) {
            var item=new ToolStripMenuItem(DelayLabel(t));
            item.Tag=t;
            item.Click+=delegate {SetDelay((int)item.Tag);SavePreferences();};
            delayMenu.DropDownItems.Add(item);
        }
        pause.Checked=preferences.Paused;
        if(pause.Checked) pause.Text="Возобновить";
        menu.Items.Add(delayMenu);SetDelay(preferences.Delay);
        pause.CheckOnClick=true;pause.CheckedChanged+=delegate {
            pause.Text=pause.Checked?"Возобновить":"Приостановить";
            Wake(pause.Checked?"Защита приостановлена":"Защита включена");
            SavePreferences();
        };
        menu.Items.Add(pause);
        autoHide.CheckOnClick=true;autoHide.Checked=preferences.AutoHide;
        autoHide.CheckedChanged+=delegate {taskbar.Enable(autoHide.Checked);SavePreferences();};
        menu.Items.Add(autoHide);
        login.Click+=delegate {UpdateLogin(true);};
        menu.Opening+=delegate {UpdateLogin(false);};
        menu.Items.Add(login);menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход",null,delegate {Application.ExitThread();});
        tray.ContextMenuStrip=menu;
        using(var source=typeof(Guard).Assembly.GetManifestResourceStream("OLED-Guard.ico"))
        using(var icon=new Icon(source,SystemInformation.SmallIconSize))
            tray.Icon=(Icon)icon.Clone();
        timer.Tick+=delegate {try {UpdateGuard();} catch {Wake("Ожидание экрана");scan.Reset();}};
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            stopping=true;taskbar.Dispose();timer.Stop();timer.Dispose();tray.Visible=false;
            if(!busy) motion.Dispose();
            var icon=tray.Icon;tray.Dispose();if(icon!=null) icon.Dispose();menu.Dispose();
        }
        base.Dispose(disposing);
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
        if(!SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using(var app=new Guard(Array.IndexOf(args,"--quick")>=0)) {
            var handle=app.Handle;
            if(Array.IndexOf(args,"--check")>=0) {
                app.panel=FindPanel();
                Console.WriteLine("Panel {0}, eligible {1}, delay {2}, paused {3}, autoHide {4}",
                    app.panel,app.Available(),app.seconds,app.pause.Checked,app.autoHide.Checked);
                return;
            }
            bool first;
            using(var mutex=new Mutex(true,InstanceName,out first)) {
                if(!first) return;
                using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,ExitSignal)) {
                    app.timer.Tick+=delegate { if(signal.WaitOne(0)) Application.ExitThread(); };
                    app.tray.Visible=true;
                    if(!System.IO.File.Exists(Preferences.FilePath)) app.SavePreferences();
                    app.timer.Start();app.taskbar.Enable(app.autoHide.Checked);Application.Run();
                }
            }
        }
    }
}
