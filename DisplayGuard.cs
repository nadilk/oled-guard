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
    readonly Preferences settings;
    readonly int displayCount;
    [StructLayout(LayoutKind.Sequential)] struct LastInput {public uint size,tick;}
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput input);
    readonly Stopwatch settle=new Stopwatch();
    uint? lastInput;
    int session,generation;
    bool suspended,reopen,confirming;
    bool busy,tracking,stopping,counting;
    internal string Status {get;private set;}
    internal DisplayGuard(DisplayInfo display,Preferences settings,int count) {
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
    internal static bool IdleSinceLastCheck(ref uint? previous,uint current) {
        bool idle=previous==current;
        previous=current;
        return idle;
    }
    internal bool Available() {
        if(displayCount==1) {
            var input=new LastInput {size=8};
            if(!GetLastInputInfo(ref input)) return false;
            return IdleSinceLastCheck(ref lastInput,input.tick) && !stopping && !SystemInformation.TerminalServerSession;
        }
        Point mouse; var focus=GetForegroundWindow();
        return !stopping && Guard.EnabledFor(displayCount,SystemInformation.TerminalServerSession)
            && focus!=IntPtr.Zero && GetCursorPos(out mouse)
            && Guard.MayCover(panel,mouse,Screen.FromHandle(focus).Bounds);
    }
    internal void Wake(string reason) {
        generation++;
        suspended=confirming=false;settle.Reset();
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
    internal void SuspendCapture() {
        if(!suspended) {
            generation++;
            elapsed.Stop();
            if(Visible) Hide();
            suspended=true;
            confirming=false;
            Status="Ожидание рабочего стола";
        }
        settle.Reset();
    }
    internal void Tick() {
        if(OverlayProbe.Interrupted(panel)) {SuspendCapture();return;}
        if(suspended) {
            if(!settle.IsRunning) settle.Start();
            if(settle.ElapsedMilliseconds<600 || busy) return;
            suspended=false;
            reopen=true;
            lastSample.Reset();
        }
        if(!Available()) {Wake("Экран используется");return;}
        if(counting && !Visible && !confirming) Status=Guard.Countdown(settings.Delay,elapsed.Elapsed.TotalSeconds);
        if(busy) {
            if(lastSample.ElapsedMilliseconds>5000) Wake("Захват недоступен");
            return;
        }
        bool due=counting && !Visible && elapsed.Elapsed.TotalSeconds>=settings.Delay;
        if(lastSample.IsRunning && lastSample.ElapsedMilliseconds<(confirming?1200:due?250:1950)) return;
        var mask=Handle;
        int token=session,epoch=generation;
        bool renew=reopen;
        reopen=false;
        tracking=busy=true;
        idle.Reset();
        if(!elapsed.IsRunning && !confirming) Status="Оценка изображения";
        lastSample.Restart();
        ThreadPool.QueueUserWorkItem(delegate {
            Motion.Result? result=null;
            var priority=Thread.CurrentThread.Priority;
            try {
                Thread.CurrentThread.Priority=ThreadPriority.BelowNormal;
                lock(motion) {
                    if(stopping) return;
                    if(renew) motion.Reopen();
                    result=motion.Sample(panel,token,mask);
                }
            }
            catch(Exception) { /* fail open on secure desktops and graphics resets */ }
            finally {Thread.CurrentThread.Priority=priority;}
            try {
                BeginInvoke((Action)delegate {
                    busy=false;
                    if(stopping || epoch!=generation) return;
                    try {
                        if(result==Motion.Result.Interrupted || OverlayProbe.Interrupted(panel)) {SuspendCapture();return;}
                        if(!Available()) {Wake("Экран используется");return;}
                        if(!result.HasValue) {Wake("Захват недоступен");lastSample.Restart();return;}
                        ApplySample(result.Value);
                    } catch {Wake("Ожидание экрана");}
                });
            } catch(InvalidOperationException) {}
        });
    }
    void ApplySample(Motion.Result result) {
        // Hold the last accepted reference through a short, unclassified flash.
        if(result==Motion.Result.Moving && counting && !confirming) {
            confirming=true;
            elapsed.Stop();
            if(Visible) Hide();
            Status="Проверка изменения";
            return;
        }
        confirming=false;
        motion.Accept();
        if(counting && result==Motion.Result.Still) elapsed.Start();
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
        if(Visible && (displayCount==1?!Available():panel.Contains(Cursor.Position))) Wake("Экран используется");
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
