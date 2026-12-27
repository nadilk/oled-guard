using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Minimal D3D11 / DXGI 1.2 bindings for the .NET Framework build. All device
// operations are serialised by the capture worker. No adapter is hardcoded.
internal sealed class DesktopCapture : IDisposable {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct OutputDesc {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string name;
        public int left,top,right,bottom,attached,rotation;
        public IntPtr monitor;
    }
    [StructLayout(LayoutKind.Sequential)] struct TextureDesc {
        public int width,height,mips,arraySize,format,samples,quality,usage,bind,cpu,misc;
    }
    [StructLayout(LayoutKind.Sequential)] struct FrameInfo {
        public long present,mouse;
        public int accumulated,coalesced,protectedContent,x,y,visible,metadata,pointerShape;
    }
    [StructLayout(LayoutKind.Sequential)] struct Mapped {
        public IntPtr data;
        public int pitch,depthPitch;
    }
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid,out IntPtr factory);
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter,int type,IntPtr module,
        uint flags,IntPtr levels,uint count,uint sdk,out IntPtr device,out int level,out IntPtr context);
    delegate int Enumerate(IntPtr self,uint index,out IntPtr item);
    delegate int Describe(IntPtr output,out OutputDesc desc);
    delegate int Duplicate(IntPtr output,IntPtr device,out IntPtr duplication);
    delegate int Duplicate1(IntPtr output,IntPtr device,uint flags,uint count,[In]int[] formats,out IntPtr duplication);
    delegate int Acquire(IntPtr dupl,uint timeout,out FrameInfo info,out IntPtr resource);
    delegate int ReleaseFrame(IntPtr dupl);
    delegate void GetDesc(IntPtr texture,out TextureDesc desc);
    delegate int CreateTexture(IntPtr dev,ref TextureDesc desc,IntPtr initial,out IntPtr texture);
    delegate void Copy(IntPtr ctx,IntPtr dst,IntPtr src);
    delegate int Map(IntPtr ctx,IntPtr texture,int sub,int type,int flags,out Mapped data);
    delegate void Unmap(IntPtr ctx,IntPtr texture,int sub);

    static T Method<T>(IntPtr ptr,int slot) where T:class {
        IntPtr address=Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr),slot*IntPtr.Size);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
    }
    static void Verify(int hr) {if(hr<0) Marshal.ThrowExceptionForHR(hr);}
    static void Release(ref IntPtr ptr) {
        if(ptr!=IntPtr.Zero){Marshal.Release(ptr);ptr=IntPtr.Zero;}
    }
    static readonly Guid FactoryId=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid OutputId=new Guid("00cddea8-939b-4b83-a340-a685226666cc");
    static readonly Guid Output5Id=new Guid("80a07424-ab52-42eb-833c-0c42fd282d98");
    static readonly Guid TextureId=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    const int NotFound=unchecked((int)0x887A0002),Timeout=unchecked((int)0x887A0027);
    IntPtr device,context,duplication,staging;
    bool held;
    internal bool FloatFrame {get;private set;}
    public readonly Rectangle ScreenBounds;
    public DesktopCapture(Rectangle rect) {
        ScreenBounds=rect;
        IntPtr factory=IntPtr.Zero;
        try {
            Guid iid=FactoryId;
            Verify(CreateDXGIFactory1(ref iid,out factory));
            for(uint a=0;;a++){
                IntPtr adapter;
                int hr=Method<Enumerate>(factory,12)(factory,a,out adapter); // EnumAdapters1
                if(hr==NotFound) break;
                Verify(hr);
                try {
                    for(uint j=0;;j++) {
                        IntPtr output;
                        hr=Method<Enumerate>(adapter,7)(adapter,j,out output);
                        if(hr==NotFound) break;
                        Verify(hr);
                        try {
                            OutputDesc d;
                            Verify(Method<Describe>(output,7)(output,out d));
                            if(d.attached==0 || Rectangle.FromLTRB(d.left,d.top,d.right,d.bottom)!=rect) continue;
                            if(d.rotation>1) throw new NotSupportedException("Rotated display");
                            int level;
                            Verify(D3D11CreateDevice(adapter,0,IntPtr.Zero,0,IntPtr.Zero,0,7,out device,out level,out context));
                            // Allow scRGB on HDR desktops. Asking only for BGRA8
                            // clips light shades before the detector sees them.
                            IntPtr output5;
                            iid=Output5Id;
                            if(Marshal.QueryInterface(output,ref iid,out output5)>=0) {
                                try {
                                    int[] formats={10,87};
                                    if(Method<Duplicate1>(output5,26)(output5,device,0,2,formats,out duplication)>=0) return;
                                } finally {Release(ref output5);}
                            }
                            IntPtr output1;
                            iid=OutputId;
                            Verify(Marshal.QueryInterface(output,ref iid,out output1));
                            try { Verify(Method<Duplicate>(output1,22)(output1,device,out duplication)); }
                            finally {Release(ref output1);}
                            return;
                        } finally { Release(ref output); }
                    }
                } finally {Release(ref adapter);}
            }
            throw new InvalidOperationException("No matching desktop output");
        } catch {Dispose();throw;}
        finally {Release(ref factory);}
    }
    // Keep ownership between samples so Windows need not copy every refresh.
    // Return false if only the hardware cursor changed or no new frame exists.
    public bool Read(Bitmap target,bool first) {
        IntPtr resource=IntPtr.Zero;
        for(int attempt=0;attempt<4;attempt++) {
            if(held) {
                held=false;
                Verify(Method<ReleaseFrame>(duplication,14)(duplication));
            }
            FrameInfo info;
            int hr=Method<Acquire>(duplication,8)(duplication,first?100u:24u,out info,out resource);
            if(hr==Timeout) return false;
            Verify(hr);
            held=true;
            if(info.present!=0 && resource!=IntPtr.Zero) break;
            // Pointer-only events can arrive even before the first desktop texture.
            Release(ref resource);
        }
        if(resource==IntPtr.Zero) return false;
        IntPtr texture=IntPtr.Zero;
        try {
            Guid iid=TextureId;
            Verify(Marshal.QueryInterface(resource,ref iid,out texture));
            TextureDesc d;
            Method<GetDesc>(texture,10)(texture,out d);
            if(d.width!=target.Width || d.height!=target.Height || (d.format!=87 && d.format!=10) || d.samples!=1)
                throw new NotSupportedException("Unexpected capture format");
            if(staging!=IntPtr.Zero && FloatFrame!=(d.format==10)) Release(ref staging);
            FloatFrame=d.format==10;
            if(staging==IntPtr.Zero) {
                d.usage=3;d.cpu=0x20000;d.bind=d.misc=0; // D3D11_USAGE_STAGING, CPU_ACCESS_READ
                Verify(Method<CreateTexture>(device,5)(device,ref d,IntPtr.Zero,out staging));
            }
            Method<Copy>(context,47)(context,staging,texture);
            Mapped data;
            // Any driver wait happens on our worker, never the window thread.
            Verify(Method<Map>(context,14)(context,staging,0,1,0,out data));
            try {
                int bytes=target.Width*4;
                if(data.pitch<bytes*(FloatFrame?2:1) || data.data==IntPtr.Zero) throw new InvalidOperationException();
                var bits=target.LockBits(new Rectangle(Point.Empty,target.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                try {
                    if(bits.Stride<bytes) throw new InvalidOperationException();
                    if(FloatFrame) PackHdr(data,bits,target.Width,target.Height);
                    else for(int y=0;y<target.Height;y++)
                        CopyBytes(IntPtr.Add(bits.Scan0,y*bits.Stride),IntPtr.Add(data.data,y*data.pitch),(UIntPtr)(uint)bytes);
                } finally {target.UnlockBits(bits);}
            } finally {Method<Unmap>(context,15)(context,staging,0);}
            return true;
        } finally { Release(ref texture);Release(ref resource); }
    }
    // Convert half-floats into a perceptual comparison scale, with headroom for
    // highlights above SDR white. This buffer is never used for display.
    static readonly byte[] hdr=MakeHdrTable();
    static byte[] MakeHdrTable() {
        var table=new byte[65536];
        for(int i=0;i<0x7c00;i++) {
            int e=i>>10, m=i&1023;
            double x=e==0 ? m/16777216.0 : (1+m/1024.0)*Math.Pow(2,e-15);
            double y=x<=3.5 ? 215*Math.Pow(x/3.5,1/2.4) : 215+22*Math.Log(x/3.5);
            table[i]=(byte)Math.Min(255,Math.Round(y));
        }
        return table;
    }
    static unsafe void PackHdr(Mapped data,BitmapData bits,int width,int height) {
        fixed(byte* table=hdr) {
            for(int y=0;y<height;y++) {
                ushort* src=(ushort*)((byte*)data.data+y*data.pitch);
                int* dst=(int*)((byte*)bits.Scan0+y*bits.Stride);
                for(int x=0;x<width;x++,src+=4)
                    dst[x]=table[src[0]]<<16 | table[src[1]]<<8 | table[src[2]];
            }
        }
    }
    [DllImport("kernel32.dll",EntryPoint="RtlMoveMemory")] static extern void CopyBytes(IntPtr dest,IntPtr src,UIntPtr bytes);
    public void Dispose() {
        if(held) {held=false;Method<ReleaseFrame>(duplication,14)(duplication);}
        Release(ref staging);Release(ref duplication);Release(ref context);Release(ref device);
    }
}
