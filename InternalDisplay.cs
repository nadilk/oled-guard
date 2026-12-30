using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Match the Windows display source to the physical output. Embedded connections
// identify a laptop panel, not its technology. Clones are deliberately excluded.
internal static class InternalDisplay {
    const uint Active=2;
    const int MoreData=122;
    [StructLayout(LayoutKind.Sequential)]
    struct Endpoint {public uint low,high,id,mode;}
    [StructLayout(LayoutKind.Sequential)]
    struct PathInfo {
        public Endpoint source;
        public uint sourceStatus;
        public Endpoint target;
        public uint technology,rotation,scaling,rateNumerator,rateDenominator,scanOrder,available,targetStatus,flags;
    }
    [StructLayout(LayoutKind.Sequential,Size=64)]
    struct Mode { public uint type; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct SourceName {
        public uint type,size,low,high,id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string name;
    }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags,ref uint np,[Out] PathInfo[] p,
        ref uint nm,[Out] Mode[] m,IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName data);
    internal static bool Embedded(uint kind) {
        return kind==0x80000000 || kind==11 || kind==13 || kind==6; // internal, eDP, embedded UDI, LVDS
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct TargetName {
        public uint type,size,low,high,id,flags,technology;
        public ushort manufacturer,product;
        public uint connector;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string path;
    }
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TargetName data);

    internal static string Key(bool embedded,string path) {
        if(embedded) return "Internal";
        if(String.IsNullOrWhiteSpace(path)) return null;
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                path.ToUpperInvariant()))).Replace("-","");
    }
    internal static DisplayInfo[] List() {
        var screens=Screen.AllScreens;
        var empty=new DisplayInfo[0];
        if(SystemInformation.TerminalServerSession) return empty;
        for(int attempt=0;attempt<3;attempt++) {
            uint np,nm;
            if(GetDisplayConfigBufferSizes(Active,out np,out nm)!=0 || np==0) break;
            var paths=new PathInfo[np];
            int error=QueryDisplayConfig(Active,ref np,paths,ref nm,new Mode[nm],IntPtr.Zero);
            if(error==MoreData) continue;
            if(error!=0 || np!=screens.Length) break;
            var list=new System.Collections.Generic.List<DisplayInfo>();
            for(int i=0;i<np;i++) {
                var src=paths[i].source;
                var dst=paths[i].target;
                var data=new SourceName {type=1,size=(uint)Marshal.SizeOf(typeof(SourceName)),
                    low=src.low,high=src.high,id=src.id};
                var target=new TargetName {type=2,size=(uint)Marshal.SizeOf(typeof(TargetName)),
                    low=dst.low,high=dst.high,id=dst.id};
                if(DisplayConfigGetDeviceInfo(ref data)!=0 || DisplayConfigGetDeviceInfo(ref target)!=0)
                    return empty;
                bool builtin=Embedded(paths[i].technology);
                string key=Key(builtin,target.path);
                var screen=Array.Find(screens,s=>String.Equals(s.DeviceName,data.name,StringComparison.OrdinalIgnoreCase));
                if(key==null || screen==null || list.Exists(d=>d.Id==key || d.Bounds==screen.Bounds)) return empty;
                string number=screen.DeviceName.Replace(@"\\.\DISPLAY","");
                list.Add(new DisplayInfo {Id=key,Bounds=screen.Bounds,Number=number,Model=(target.name??"").Trim(),
                    DevicePath=target.path,
                    Primary=screen.Primary,Embedded=builtin});
            }
            list.Sort((a,b)=>a.Embedded!=b.Embedded?(a.Embedded?-1:1):String.CompareOrdinal(a.Name,b.Name));
            return list.ToArray();
        }
        return empty;
    }
}

internal sealed class DisplayInfo {
    public string Id,Number,Model,DevicePath;
    public string Name {
        get {return Number+" · "+(Embedded?Ui.BuiltIn:string.IsNullOrWhiteSpace(Model)?Ui.Monitor:Model);}
    }
    public Rectangle Bounds;
    public bool Primary,Embedded;
    public bool Same(DisplayInfo other) {
        return Id==other.Id && Bounds==other.Bounds && Number==other.Number && Model==other.Model && Embedded==other.Embedded && Primary==other.Primary && DevicePath==other.DevicePath;
    }
}
