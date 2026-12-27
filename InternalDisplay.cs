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
    internal static Rectangle Find(Screen[] screens) {
        for(int attempt=0;attempt<3;attempt++) {
            uint np,nm;
            if(GetDisplayConfigBufferSizes(Active,out np,out nm)!=0 || np==0) break;
            var paths=new PathInfo[np];
            int error=QueryDisplayConfig(Active,ref np,paths,ref nm,new Mode[nm],IntPtr.Zero);
            if(error==MoreData) continue;
            if(error!=0 || np!=screens.Length) break;
            string panel=null;
            for(int i=0;i<np;i++) {
                if(!Embedded(paths[i].technology)) continue;
                if(panel!=null) return Rectangle.Empty;
                var src=paths[i].source;
                var data=new SourceName {type=1,size=(uint)Marshal.SizeOf(typeof(SourceName)),
                    low=src.low,high=src.high,id=src.id};
                if(DisplayConfigGetDeviceInfo(ref data)!=0) return Rectangle.Empty;
                panel=data.name;
            }
            foreach(var screen in screens)
                if(String.Equals(screen.DeviceName,panel,StringComparison.OrdinalIgnoreCase))
                    return screen.Bounds;
            break;
        }
        return Rectangle.Empty;
    }
}
