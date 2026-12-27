using System;
using System.IO;
using System.Text;

internal sealed class Preferences {
    internal static readonly int[] Delays={10,30,60,180,300,600};
    internal static string FilePath {
        get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OLED-Guard","settings.ini");}
    }
    internal int Delay=180;
    internal bool AutoHide=true,Paused;
    internal static Preferences Read(string path,bool quick=false) {
        var p=new Preferences();
        if(quick) p.Delay=10;
        if(!File.Exists(path)) return p;
        try {
            foreach(string line in File.ReadAllLines(path)) {
                string[] fields=line.Split('=');
                if(fields.Length!=2)continue;
                int delay;bool flag;
                switch(fields[0].Trim()) {
                    case "DelaySeconds":
                        if(int.TryParse(fields[1],out delay) && Array.IndexOf(Delays,delay)>=0) p.Delay=delay;
                        break;
                    case "AutoHide":
                        if(bool.TryParse(fields[1],out flag)) p.AutoHide=flag;
                        break;
                    case "Paused":
                        if(bool.TryParse(fields[1],out flag)) p.Paused=flag;
                        break;
                }
            }
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
        return p;
    }
    internal void Save(string path) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllLines(temp,new[]{"DelaySeconds="+Delay,"AutoHide="+AutoHide,"Paused="+Paused},Encoding.UTF8);
            if(File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally {if(File.Exists(temp)) File.Delete(temp);}
    }
}
