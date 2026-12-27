using System;
using System.Management;
using System.Collections.Generic;

internal interface IBrightnessDevice {
    int Read();
    void Set(int level);
}

internal sealed class WmiBrightness : IBrightnessDevice {
    readonly string path;
    internal WmiBrightness(string devicePath) {path=devicePath;}

    // DisplayConfig returns a device interface path, WMI a PnP ID with
    // an instance suffix. Match the entire device, including the connector.
    internal static bool Matches(string path,string instance) {
        if(String.IsNullOrEmpty(path) || String.IsNullOrEmpty(instance) ||
            !path.StartsWith(@"\\?\",StringComparison.Ordinal)) return false;
        int end=path.LastIndexOf("#{",StringComparison.Ordinal);
        if(end<=4) return false;
        string id=path.Substring(4,end-4).Replace('#','\\');
        uint index;
        return instance.StartsWith(id+"_",StringComparison.OrdinalIgnoreCase) &&
               UInt32.TryParse(instance.Substring(id.Length+1),out index);
    }
    ManagementObject Find(string type) {
        using(var query=new ManagementObjectSearcher(@"root\wmi","SELECT * FROM "+type))
        using(var items=query.Get()) {
            foreach(ManagementObject item in items) {
                if((bool)item["Active"] && Matches(path,(string)item["InstanceName"])) return item;
                item.Dispose();
            }
        }
        throw new InvalidOperationException("Brightness control unavailable for this display");
    }
    public int Read() {
        using(var item=Find("WmiMonitorBrightness")) {
            return (byte)item["CurrentBrightness"];
        }
    }
    public void Set(int level) {
        using(var item=Find("WmiMonitorBrightnessMethods"))
        using(var args=item.GetMethodParameters("WmiSetBrightness")) {
            args["Timeout"]=0u;
            args["Brightness"]=checked((byte)level);
            // Some WMI providers apply the change and return no output object.
            using(var result=item.InvokeMethod("WmiSetBrightness",args,null)) {}
        }
    }
}

// All producers and Pump run on the WinForms thread. Keep one mutable
// target per physical display, even when its DisplayGuard is recreated.
internal sealed class BrightnessQueue {
    internal const int IntervalMs=1200;
    readonly Func<long> now;
    readonly Dictionary<string,PanelBrightness> panels=
        new Dictionary<string,PanelBrightness>(StringComparer.OrdinalIgnoreCase);
    readonly List<PanelBrightness> pending=new List<PanelBrightness>();
    long next;
    bool pumping;
    internal BrightnessQueue(Func<long> clock=null) {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        now=clock??(()=>watch.ElapsedMilliseconds);
    }
    internal PanelBrightness ForDisplay(string path) {
        PanelBrightness panel;
        if(!panels.TryGetValue(path??"",out panel)) {
            panel=new PanelBrightness(this,new WmiBrightness(path));
            panels.Add(path??"",panel);
        }
        return panel;
    }
    internal bool Pending {get{return pending.Count!=0;}}
    internal void Schedule(PanelBrightness panel) {
        if(!pending.Contains(panel)) pending.Add(panel);
    }
    internal void Pump() {
        // WMI may pump window messages during a synchronous call.
        if(pumping || !Pending || now()<next) return;
        pumping=true;
        try {
            while(Pending) {
                var panel=pending[0];
                int? level=panel.NextWrite();
                pending.RemoveAt(0);
                if(!level.HasValue && !panel.Pending) continue;
                // Rotate for fairness. A request arriving inside Set updates
                // the same slot and cannot start another hardware call.
                pending.Add(panel);
                if(!level.HasValue) {next=now()+IntervalMs;break;} // transient read error
                try {panel.Device.Set(level.Value);}
                catch { /* Verify even on error: the driver may have accepted the command. */ }
                finally {
                    next=now()+IntervalMs;
                    panel.Sent(level.Value);
                }
                break;
            }
        } finally {pumping=false;}
    }
    // Only used after Application.Run returns, with all masks released.
    internal void Drain() {
        long limit=now()+4*IntervalMs;
        while(Pending && now()<limit) {
            Pump();
            if(Pending) System.Threading.Thread.Sleep((int)Math.Max(1,Math.Min(next,limit)-now()));
        }
    }
}

// No delayed callback owns a copy of the target. On each turn evaluate
// the latest request and verify ownership before touching the panel.
internal sealed class PanelBrightness {
    readonly BrightnessQueue queue;
    internal readonly IBrightnessDevice Device;
    int original,target,last,attempts,readErrors;
    bool checking;
    internal bool Pending {get;private set;}
    internal int Level {get;private set;}
    internal bool Active {get;private set;}
    internal bool Previewing {get;private set;}
    string error;
    internal PanelBrightness(BrightnessQueue queue,IBrightnessDevice device) {
        this.queue=queue;
        Device=device;
    }
    void Request(int value) {
        if(target!=value) attempts=readErrors=0;
        target=value;
        Pending=checking || last!=target;
        if(Pending) queue.Schedule(this);
    }
    internal void Sent(int value) {
        last=value;
        checking=Pending=true;
        if(target==value) attempts++;
    }
    internal int? NextWrite() {
        if(!Pending) return null;
        int value;
        try {value=Device.Read();}
        catch {
            if(++readErrors<3) return null;
            return Fail("Яркость недоступна");
        }
        readErrors=0;
        if(!Pending) return null;
        if(value!=Level && value!=original) {
            // A manual adjustment cancels both the request and any retry.
            Active=Previewing=false;
            return Fail("Яркость изменена");
        }
        // A delayed read can still echo the value before the last write.
        // Always send a reversal if that write wasn't verified yet.
        if(value==target && (!checking || last==target)) {
            last=value;
            checking=Pending=false;
            attempts=0;
            return null;
        }
        if(attempts>=3) return Fail("Яркость недоступна");
        return target;
    }
    int? Fail(string message) {
        error=message;
        checking=Pending=false;
        attempts=readErrors=0;
        return null;
    }
    internal string TakeError() {
        var message=error;
        error=null;
        return message;
    }
    internal bool Dim(int level) {
        if(Active || Pending || level<=0 || level>100) return false;
        try {original=Device.Read();}
        catch {return false;}
        target=last=original;
        Level=Math.Min(original,level);
        Active=true;
        Request(Level);
        return true;
    }
    internal void Preview(bool show) {
        if(!Active || Previewing==show) return;
        Previewing=show;
        Request(show?original:Level);
    }
    internal bool StillDimmed() {
        if(!Active || Pending) return Active;
        try {
            if(Device.Read()!=target) Active=Previewing=false;
        } catch { /* Keep ownership until we can verify the level. */ }
        return Active;
    }
    internal void Restore() {
        if(!Active) return;
        Active=Previewing=false;
        Request(original);
    }
}
