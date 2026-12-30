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
    readonly int shadeOpacity;
    bool shadePreview;
    internal bool Protected {get{return Dimmed || shadePreview;}}
    internal bool Dimmed {get{return IsHandleCreated && IsWindowVisible(Handle);}}
    string ProtectedStatus {get{
        if(shadePreview) return "Курсор на экране";
        return shadeOpacity>0?Guard.ModeLabel(shadeOpacity):"Экран затемнён";
    }}
    internal bool WaitingForPointer {get{return visit.Pending;}}
    uint? lastInput;
    int session,generation;
    bool suspended,reopen,confirming;
    bool busy,tracking,stopping,counting;
    internal string Status {get;private set;}
    internal DisplayGuard(DisplayInfo display,Preferences settings,int count) {
        this.display=display;
        this.settings=settings;
        shadeOpacity=settings.ShadeOpacity;
        visit=new PointerVisit(settings);
        displayCount=count;
        panel=display.Bounds;
        AutoScaleMode=AutoScaleMode.None; FormBorderStyle=FormBorderStyle.None;
        BackColor=Color.Black; ShowInTaskbar=false; StartPosition=FormStartPosition.Manual;
        // Form.TopMost activates the hidden handle during creation. Protect()
        // sets the topmost position and NOACTIVATE together on first display.
        Text="OLED Guard"; Size=new Size(100,100);
        if(shadeOpacity>0) {Enabled=false;Opacity=shadeOpacity/100.0;}
        Status="Оценка изображения";
    }
    protected override bool ShowWithoutActivation {get {return true;}}
    protected override CreateParams CreateParams {
        get {
            var p=base.CreateParams;
            p.ExStyle |= 0x08000080; // NOACTIVATE | TOOLWINDOW
            if(shadeOpacity>0) p.ExStyle |= 0x00080020; // LAYERED | TRANSPARENT: pass input through
            return p;
        }
    }
    internal static bool IdleSinceLastCheck(ref uint? previous,uint current) {
        bool idle=previous==current;
        previous=current;
        return idle;
    }
    // Observe short crossings between the more expensive desktop checks.
    internal void TrackPointer(Point mouse) {
        if(!panel.Contains(mouse)) {
            if(shadePreview) ReadyToSample(true);
            else visit.Leave();
            return;
        }
        if(!counting && !Protected) return;
        visit.Enter(clock.ElapsedMilliseconds);
        if((shadeOpacity>0 && Dimmed) || !visit.Pending || Control.MouseButtons!=MouseButtons.None)
            ReadyToSample(true);
    }
    internal bool CheckPointer(Point mouse,Rectangle active,bool pressed,long now,bool overlayFocus=false) {
        // An exit may be the first event after the deadline.
        bool expired=shadePreview && visit.Expired(now);
        bool ready=visit.Ready(panel,mouse,active,pressed,now,overlayFocus);
        if(expired) return false;
        if(shadeOpacity>0 && Protected && (ready || visit.Pending) && shadePreview!=visit.Pending) {
            shadePreview=visit.Pending;
            if(shadePreview) HideMask();
            else if(!Protect()) return false;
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
        return CheckForeground(focus,Screen.FromHandle(focus).Bounds,mouse,
            panel.Contains(mouse) && Control.MouseButtons!=MouseButtons.None,clock.ElapsedMilliseconds,interrupted);
    }
    internal bool CheckForeground(IntPtr focus,Rectangle active,Point mouse,bool pressed,long now,bool interrupted=false) {
        // Never interpret the mask itself as interaction. A real pointer visit
        // still counts, as does a switch to another window on this monitor.
        bool overlayFocus=active==panel && ((IsHandleCreated && focus==Handle) ||
            (interrupted && OverlayProbe.Covers(focus,panel)));
        return CheckPointer(mouse,active,pressed,now,overlayFocus);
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
        shadePreview=false;
        HideMask();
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
            if(!shadePreview) visit.Leave();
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
        if(Protected && !suspended && !confirming) Status=ProtectedStatus;
        IntPtr bar;
        if(HandleOverlay(OverlayProbe.Inspect(panel,Dimmed?Handle:IntPtr.Zero,out bar))) return;
        if(suspended && !settle.IsRunning) settle.Start();
        bool settling=suspended && settle.ElapsedMilliseconds<600;
        if(settling && !Protected) return;
        if(!ReadyToSample() || settling) return;
        if(bar!=IntPtr.Zero && Dimmed) RestoreAboveTaskbar(Handle,bar);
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
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr h,string key,IntPtr value);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int command);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int width,int height,uint flags);
    const uint NoActivate=0x10,ShowWindowFlag=0x40,NoOwnerZOrder=0x200;
    static readonly IntPtr TopmostWindow=new IntPtr(-1);
    internal static void RestoreAboveTaskbar(IntPtr mask,IntPtr bar) {
        // Insert immediately above the taskbar, leaving menus and other higher
        // windows in place. Do not re-show the mask or change keyboard focus.
        const uint Previous=3,NoSize=1,NoMove=2;
        var above=GetWindow(bar,Previous);
        if(above==mask) return;
        SetWindowPos(mask,above==IntPtr.Zero?TopmostWindow:above,0,0,0,0,
            NoMove|NoSize|NoActivate|NoOwnerZOrder);
    }
    void HideMask() {
        if(Dimmed) ShowWindow(Handle,0); // SW_HIDE
    }
    internal bool Protect() {
        // Tell Explorer before showing the mask that it is not a fullscreen app.
        if(!SetProp(Handle,"NonRudeHWND",new IntPtr(1))) {Wake("Ожидание экрана");return false;}
        if(!SetWindowDisplayAffinity(Handle,0x11)) {Wake("Нельзя исключить маску");return false;}
        // Form.Show can transfer focus from the tray menu on the first show.
        if(!SetWindowPos(Handle,TopmostWindow,panel.Left,panel.Top,panel.Width,panel.Height,
                NoActivate|ShowWindowFlag|NoOwnerZOrder) || !Dimmed || Bounds!=panel) {
            Wake("Проверка размеров");return false;
        }
        Status=ProtectedStatus;
        return true;
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x21) {m.Result=new IntPtr(3);return;} // WM_MOUSEACTIVATE -> MA_NOACTIVATE
        base.WndProc(ref m);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if(!Dimmed) return;
        if(displayCount==1) {
            if(!Available()) Wake("Экран используется");
        } else if(e.Button!=MouseButtons.None) Wake("Экран используется");
        else if(panel.Contains(Cursor.Position)) visit.Enter(clock.ElapsedMilliseconds);
    }
    protected override void OnMouseLeave(EventArgs e) {
        base.OnMouseLeave(e);
        if(shadeOpacity==0 && !panel.Contains(Cursor.Position)) visit.Leave();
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
