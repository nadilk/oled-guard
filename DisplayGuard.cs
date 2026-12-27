using System;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;

// Distinguish a short crossing from intentional use. Never create a new
// mask while the cursor is on this panel, even during the grace period.
internal sealed class PointerVisit {
    readonly Preferences settings;
    internal PointerVisit(Preferences settings) {this.settings=settings;}
    long? entered;
    internal bool Pending {get;private set;}
    internal void Leave() {entered=null;Pending=false;}
    internal bool Expired(long now) {
        return entered.HasValue && now-entered.Value>=settings.PointerDelayMs;
    }
    internal void Enter(long now) {
        if(!entered.HasValue) entered=now;
        Pending=!Expired(now);
    }
    internal bool Ready(Rectangle panel,Point mouse,Rectangle focus,bool pressed,long now,bool overlayFocus=false) {
        if(!panel.Contains(mouse)) Leave();
        if(Guard.MayCover(panel,mouse,focus,overlayFocus)) return true;
        if(focus.IsEmpty || (focus==panel && !overlayFocus) || pressed || panel.IsEmpty) {
            Leave();
            return false;
        }
        Enter(now);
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
    readonly PointerVisit visit;
    readonly PanelBrightness brightness;
    internal bool Protected {get{return Visible || brightness.Active;}}
    internal bool Dimmed {get{return Visible || (brightness.Active && !brightness.Previewing && !brightness.Pending);}}
    string ProtectedStatus {get{
        if(Visible) return "Экран затемнён";
        if(brightness.Previewing) return "Курсор на экране";
        return brightness.Pending?"Изменение яркости":"Яркость "+brightness.Level+"%";
    }}
    internal bool WaitingForPointer {get{return visit.Pending;}}
    uint? lastInput;
    int session,generation;
    bool suspended,reopen,confirming;
    bool busy,tracking,stopping,counting;
    internal string Status {get;private set;}
    internal DisplayGuard(DisplayInfo display,Preferences settings,int count,PanelBrightness brightness) {
        this.display=display;
        this.brightness=brightness;
        this.settings=settings;
        visit=new PointerVisit(settings);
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
    void RecordExit(long now) {
        if(settings.Brightness>0 && (counting || brightness.Active) && visit.Pending && !visit.Expired(now))
            brightness.BriefExit();
    }
    // In brightness mode there is no window to receive mouse-move events.
    // Observe short crossings between the more expensive desktop checks.
    internal void TrackPointer(Point mouse) {
        if(!panel.Contains(mouse)) {
            if(brightness.Previewing) ReadyToSample(true);
            else {
                if(visit.Pending) RecordExit(clock.ElapsedMilliseconds);
                visit.Leave();
            }
            return;
        }
        if(!counting && !Protected) return;
        visit.Enter(clock.ElapsedMilliseconds);
        if((brightness.Active && !brightness.Previewing) || !visit.Pending || Control.MouseButtons!=MouseButtons.None)
            ReadyToSample(true);
    }
    internal bool CheckPointer(Point mouse,Rectangle active,bool pressed,long now,bool overlayFocus=false) {
        // An exit may be the first event after the deadline.
        bool expired=brightness.Previewing && visit.Expired(now);
        if(!panel.Contains(mouse)) RecordExit(now);
        bool ready=visit.Ready(panel,mouse,active,pressed,now,overlayFocus);
        if(expired) return false;
        if(brightness.Active && (ready || visit.Pending) && brightness.Previewing!=visit.Pending) {
            brightness.Preview(visit.Pending);
            Status=ProtectedStatus;
        }
        return ready;
    }
    internal bool Available(bool interrupted=false) {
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
        var active=Screen.FromHandle(focus).Bounds;
        // A system overlay can take focus on this panel without the user
        // switching to an application underneath it. Still honor the pointer.
        bool overlayFocus=interrupted && active==panel && OverlayProbe.Covers(focus,panel);
        return CheckPointer(mouse,active,
            panel.Contains(mouse) && Control.MouseButtons!=MouseButtons.None,clock.ElapsedMilliseconds,overlayFocus);
    }
    bool ReadyToSample(bool interrupted=false) {
        if(Available(interrupted)) return true;
        if(!visit.Pending) {
            // Focus can disappear between the overlay check and reading input.
            if(OverlayProbe.DesktopUnavailable()) SuspendCapture();
            else Wake("Экран используется");
        }
        return false;
    }
    void Uncover() {
        if(Visible) Hide();
        brightness.Restore();
    }
    internal void Wake(string reason) {
        generation++;
        suspended=confirming=false;settle.Reset();
        if(tracking) {session++;tracking=false;idle.Restart();}
        counting=false;
        elapsed.Reset();lastSample.Reset();
        Uncover();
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
            if(!brightness.Previewing) visit.Leave();
            generation++;
            elapsed.Stop();
            suspended=true;
            confirming=false;
            Status="Ожидание рабочего стола";
        }
        settle.Reset();
    }
    internal bool HandleOverlay(OverlayProbe.State state) {
        if(state==OverlayProbe.State.Clear) return false;
        if(state==OverlayProbe.State.Activity) Wake("Экран используется");
        else {
            SuspendCapture();
            if(Protected && !OverlayProbe.DesktopUnavailable()) ReadyToSample(true);
        }
        return true;
    }
    internal void Tick() {
        var error=brightness.TakeError();
        if(error!=null) {Wake(error);return;}
        if(brightness.Active && !suspended && !confirming) Status=ProtectedStatus;
        if(HandleOverlay(OverlayProbe.Inspect(panel))) return;
        if(suspended && !settle.IsRunning) settle.Start();
        bool settling=suspended && settle.ElapsedMilliseconds<600;
        if(settling && !Protected) return;
        if(!ReadyToSample() || settling) return;
        if(busy) {
            if(lastSample.ElapsedMilliseconds>5000) Wake("Захват недоступен");
            return;
        }
        if(suspended) {
            suspended=false;
            reopen=true;
            lastSample.Reset();
        }
        if(counting && !Protected && !confirming) Status=Guard.Countdown(settings.Delay,elapsed.Elapsed.TotalSeconds);
        bool due=counting && !Protected && elapsed.Elapsed.TotalSeconds>=settings.Delay;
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
                        if(HandleOverlay(OverlayProbe.Inspect(panel))) return;
                        if(result==Motion.Result.Interrupted) {SuspendCapture();return;}
                        if(!ReadyToSample()) return;
                        if(!result.HasValue) {Wake("Захват недоступен");lastSample.Restart();return;}
                        ApplySample(result.Value);
                    } catch {Wake("Ожидание экрана");}
                });
            } catch(InvalidOperationException) {}
        });
    }
    internal void ApplySample(Motion.Result result) {
        // Keep both the reference and the mask until the change persists.
        // A transient window over an empty desktop also produces a First frame.
        if(counting && !confirming && (result==Motion.Result.Moving || result==Motion.Result.First)) {
            confirming=true;
            elapsed.Stop();
            Status="Проверка изменения";
            return;
        }
        confirming=false;
        motion.Accept();
        if(counting && result==Motion.Result.Still) elapsed.Start();
        if(result!=Motion.Result.Still || !elapsed.IsRunning) {
            Uncover();
            elapsed.Restart();
            counting=result!=Motion.Result.Moving;
            Status=counting ? Guard.Countdown(settings.Delay,0) : "Есть движение";
            return;
        }
        if(Protected) {
            if(brightness.Active && !brightness.StillDimmed()) {Wake("Яркость изменена");return;}
            Status=ProtectedStatus;
            return;
        }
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
        Protect();
    }
    internal void Protect() {
        if(settings.Brightness>0) {
            if(!brightness.Dim(settings.Brightness)) {Wake("Яркость недоступна");return;}
            Status=ProtectedStatus;
            return;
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
            brightness.Restore();
            if(busy) ThreadPool.QueueUserWorkItem(delegate {lock(motion) motion.Dispose();});
            else motion.Dispose();
        }
        base.Dispose(disposing);
    }
}
