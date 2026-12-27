using System;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;

// One non-activating mask and capture session per selected display.
internal sealed class DisplayGuard : Form {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    readonly Stopwatch elapsed=new Stopwatch(), lastSample=new Stopwatch(), idle=new Stopwatch();
    readonly Motion motion=new Motion();
    readonly Rectangle panel;
    readonly DisplayInfo display;
    readonly DisplaySettings settings;
    readonly int displayCount;
    int session;
    bool busy,tracking,stopping,counting;
    internal string Status {get;private set;}
    internal DisplayGuard(DisplayInfo display,DisplaySettings settings,int count) {
        this.display=display;
        this.settings=settings;
        displayCount=count;
        panel=display.Bounds;
        AutoScaleMode=AutoScaleMode.None; FormBorderStyle=FormBorderStyle.None;
        BackColor=Color.Black; ShowInTaskbar=false; StartPosition=FormStartPosition.Manual;
        TopMost=true; Text="OLED Guard"; Size=new Size(100,100);
        Status="Оценка изображения";
    }
    protected override bool ShowWithoutActivation {get {return true;}}
    protected override CreateParams CreateParams {
        get {var p=base.CreateParams; p.ExStyle |= 0x08000080; return p;}
    }
    internal bool Available() {
        Point mouse; var focus=GetForegroundWindow();
        return !stopping && Guard.EnabledFor(displayCount,SystemInformation.TerminalServerSession)
            && focus!=IntPtr.Zero && GetCursorPos(out mouse)
            && Guard.MayCover(panel,mouse,Screen.FromHandle(focus).Bounds);
    }
    internal void Wake(string reason) {
        if(tracking) {session++;tracking=false;idle.Restart();}
        counting=false;
        elapsed.Reset();lastSample.Reset();
        if(Visible) Hide();
        if(!busy && idle.IsRunning && idle.ElapsedMilliseconds>=10000) {
            idle.Reset();busy=true;
            ThreadPool.QueueUserWorkItem(delegate {
                lock(motion) motion.Dispose();
                try {BeginInvoke((Action)delegate {busy=false;});}
                catch(InvalidOperationException) {}
            });
        }
        Status=reason;
    }
    internal void Tick() {
        if(!Available()) {Wake("Экран используется");return;}
        if(counting && !Visible) Status=Guard.Countdown(settings.Delay,elapsed.Elapsed.TotalSeconds);
        if(busy) {
            if(lastSample.ElapsedMilliseconds>5000) Wake("Захват недоступен");
            return;
        }
        bool due=counting && !Visible && elapsed.Elapsed.TotalSeconds>=settings.Delay;
        if(lastSample.IsRunning && lastSample.ElapsedMilliseconds<(due?250:1950)) return;
        var mask=Handle;
        int token=session;
        tracking=busy=true;
        idle.Reset();
        if(!elapsed.IsRunning) Status="Оценка изображения";
        lastSample.Restart();
        ThreadPool.QueueUserWorkItem(delegate {
            Motion.Result? result=null;
            var priority=Thread.CurrentThread.Priority;
            try {
                Thread.CurrentThread.Priority=ThreadPriority.BelowNormal;
                lock(motion) {
                    if(stopping) return;
                    result=motion.Sample(panel,token,mask);
                }
            }
            catch(Exception) { /* fail open on secure desktops and graphics resets */ }
            finally {Thread.CurrentThread.Priority=priority;}
            try {
                BeginInvoke((Action)delegate {
                    busy=false;
                    if(stopping || token!=session) return;
                    try {
                        if(!Available()) {Wake("Экран используется");return;}
                        if(!result.HasValue) {Wake("Захват недоступен");lastSample.Restart();return;}
                        ApplySample(result.Value);
                    } catch {Wake("Ожидание экрана");}
                });
            } catch(InvalidOperationException) {}
        });
    }
    void ApplySample(Motion.Result result) {
        if(result!=Motion.Result.Still || !elapsed.IsRunning) {
            if(Visible) Hide();
            elapsed.Restart();
            counting=result!=Motion.Result.Moving;
            Status=counting ? Guard.Countdown(settings.Delay,0) : "Есть движение";
            return;
        }
        if(Visible) return;
        counting=true;
        if(elapsed.Elapsed.TotalSeconds<settings.Delay) {
            Status=Guard.Countdown(settings.Delay,elapsed.Elapsed.TotalSeconds);
            return;
        }
        var current=InternalDisplay.List();
        if(current.Length!=displayCount || !Array.Exists(current,display.Same) || !Available()) {
            Wake("Проверка экрана");return;
        }
        if(!SetWindowDisplayAffinity(Handle,0x11)) {Wake("Нельзя исключить маску");return;}
        Bounds=panel;
        Show();
        Bounds=panel;
        if(Bounds!=panel) {Wake("Проверка размеров");return;}
        Status="Экран затемнён";
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if(Visible && panel.Contains(Cursor.Position)) Wake("Экран используется");
    }
    protected override void OnMouseDown(MouseEventArgs e) {Wake("Экран используется");}
    protected override void Dispose(bool disposing) {
        if(disposing && !stopping) {
            stopping=true;
            if(busy) ThreadPool.QueueUserWorkItem(delegate {lock(motion) motion.Dispose();});
            else motion.Dispose();
        }
        base.Dispose(disposing);
    }
}
