using System;
using System.Management;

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
        using(var item=Find("WmiMonitorBrightness")) return (byte)item["CurrentBrightness"];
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

// Only undo a change that is still ours. A manual adjustment takes priority.
internal sealed class PanelBrightness {
    readonly IBrightnessDevice device;
    int original;
    internal int Level {get;private set;}
    internal bool Active {get;private set;}
    internal PanelBrightness(IBrightnessDevice device) {this.device=device;}
    internal bool Dim(int target) {
        if(Active || target<=0 || target>100) return false;
        try {
            original=device.Read();
            Level=Math.Min(original,target);
            if(Level!=original) device.Set(Level);
            Active=true;
            return true;
        } catch {return false;}
    }
    internal bool StillDimmed() {
        if(!Active) return false;
        try {
            if(device.Read()!=Level) Active=false;
        } catch { /* Keep ownership until we can verify the level. */ }
        return Active;
    }
    internal bool Restore() {
        if(!Active) return true;
        try {
            if(Level!=original && device.Read()==Level) device.Set(original);
            Active=false;
            return true;
        } catch {return false;}
    }
}
