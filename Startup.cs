using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

// Use the same per-user shortcut as Windows Settings. Never add a second Run key.
internal sealed class Startup {
    readonly string path,exe;
    internal Startup() : this(Environment.GetFolderPath(Environment.SpecialFolder.Startup),Application.ExecutablePath) {}
    internal Startup(string folder,string executable) {
        if(String.IsNullOrEmpty(folder)) throw new DirectoryNotFoundException();
        path=Path.Combine(folder,Edition.Name+".lnk");
        exe=Path.GetFullPath(executable);
    }
    static void Shortcut(string link,Action<dynamic> callback) {
        object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        try {
            object item=((dynamic)shell).CreateShortcut(link);
            try { callback(item); }
            finally { Marshal.FinalReleaseComObject(item); }
        } finally { Marshal.FinalReleaseComObject(shell); }
    }
    string Target() {
        if(!File.Exists(path)) return null;
        string value=null;
        Shortcut(path,item=>{value=item.TargetPath;});
        return value;
    }
    internal bool Registered {get{return String.Equals(Target(),exe,StringComparison.OrdinalIgnoreCase);}}
    internal bool DisabledByWindows {
        get {
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder")) {
                var data=key==null?null:key.GetValue(Path.GetFileName(path)) as byte[];
                return data!=null && data.Length>0 && (data[0]==3 || data[0]==7);
            }
        }
    }
    internal void Set(bool on) {
        string target=Target();
        if(!on) {
            if(String.Equals(target,exe,StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            return;
        }
        if(target!=null && !String.Equals(Path.GetFileName(target),Edition.Portable?Edition.PortableFile:"OLED-Guard.exe",StringComparison.OrdinalIgnoreCase)
           && !String.Equals(target,exe,StringComparison.OrdinalIgnoreCase))
            throw new IOException(Ui.T("Another program already uses this shortcut name.","Имя ярлыка уже используется другой программой."));
        Shortcut(path,item=>{
            item.TargetPath=exe;
            item.Arguments="";
            item.WorkingDirectory=Path.GetDirectoryName(exe);
            item.IconLocation=exe+",0";
            item.Description=Edition.Name;
            item.Save();
        });
        if(!Registered) throw new IOException(Ui.T("Could not verify the shortcut.","Не удалось проверить ярлык."));
    }
}
