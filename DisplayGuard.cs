using System;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;

// Distinguish a short crossing from intentional use. Never create a new
// mask while the cursor is on this panel, even during the grace period.
internal sealed class PointerVisit {
    internal const int GraceMs=750;
    long? entered;
    internal bool Pending {get;private set;}
    internal void Leave() {entered=null;Pending=false;}
    internal void Enter(long now) {
        if(!entered.HasValue) entered=now;
    }
    internal bool Ready(Rectangle panel,Point mouse,Rectangle focus,bool pressed,long now) {
        if(!panel.Contains(mouse)) Leave();
        if(Guard.MayCover(panel,mouse,focus)) return true;
        if(focus.IsEmpty || focus==panel || pressed || panel.IsEmpty) {
            Leave();
            return false;
        }
        Enter(now);
        Pending=now-entered.Value<GraceMs;
        return false;
    }
}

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
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly PointerVisit visit=new PointerVisit();
    internal bool WaitingForPointer {get{return visit.Pending;}}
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
        if(stopping || !Guard.EnabledFor(displayCount,SystemInformation.TerminalServerSession)
            || focus==IntPtr.Zero || !GetCursorPos(out mouse)) {
            visit.Leave();
            return false;
        }
        return visit.Ready(panel,mouse,Screen.FromHandle(focus).Bounds,
            panel.Contains(mouse) && Control.MouseButtons!=MouseButtons.None,clock.ElapsedMilliseconds);
    }
    bool ReadyToSample() {
        if(Available()) return true;
        if(!visit.Pending) Wake("Экран используется");
        return false;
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
        visit.Leave();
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
        if(!ReadyToSample()) return;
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
                        if(!ReadyToSample()) return;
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
        if(current.Length!=displayCount || !Array.Exists(current,display.Same)) {
            Wake("Проверка экрана");return;
        }
        if(!ReadyToSample()) return;
        if(!SetWindowDisplayAffinity(Handle,0x11)) {Wake("Нельзя исключить маску");return;}
        Bounds=panel;
        Show();
        Bounds=panel;
        if(Bounds!=panel) {Wake("Проверка размеров");return;}
        Status="Экран затемнён";
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if(!Visible) return;
        if(displayCount==1) {
            if(!Available()) Wake("Экран используется");
        } else if(e.Button!=MouseButtons.None) Wake("Экран используется");
        else if(panel.Contains(Cursor.Position)) visit.Enter(clock.ElapsedMilliseconds);
    }
    protected override void OnMouseLeave(EventArgs e) {
        base.OnMouseLeave(e);
        if(!panel.Contains(Cursor.Position)) visit.Leave();
    }
    protected override void OnMouseWheel(MouseEventArgs e) {Wake("Экран используется");}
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
