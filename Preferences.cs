using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

internal sealed class DisplaySettings {
    internal int Delay=180;
    internal bool Dim,AutoHide;
}

internal sealed class Preferences {
    internal static readonly int[] Delays={10,30,60,180,300,600};
    internal static string FilePath {
        get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OLED-Guard","settings.ini");}
    }
    readonly Dictionary<string,DisplaySettings> profiles=new Dictionary<string,DisplaySettings>();
    internal bool Paused,CheckUpdates=true;
    internal DisplaySettings For(string id) {
        DisplaySettings value;
        if(!profiles.TryGetValue(id,out value)) {
            bool laptop=id=="Internal";
            profiles.Add(id,value=new DisplaySettings {Dim=laptop,AutoHide=laptop});
        }
        return value;
    }
    internal static Preferences Read(string path,bool quick=false) {
        var p=new Preferences();
        var laptop=p.For("Internal");
        if(quick) laptop.Delay=10;
        if(!File.Exists(path)) return p;
        try {
            foreach(string line in File.ReadAllLines(path)) {
                string[] fields=line.Split('=');
                if(fields.Length!=2) continue;
                var key=fields[0].Trim();
                bool flag;
                if(key=="Paused" || key=="CheckUpdates") {
                    if(bool.TryParse(fields[1],out flag)) {
                        if(key=="Paused") p.Paused=flag;
                        else p.CheckUpdates=flag;
                    }
                    continue;
                }
                // Unprefixed values from 1.0 belong only to the laptop.
                var profile=laptop;
                int dot=key.IndexOf('.');
                if(dot>=0) {
                    string id=key.Substring(0,dot);
                    if(id!="Internal" && !System.Text.RegularExpressions.Regex.IsMatch(id,"^[A-F0-9]{64}$")) continue;
                    profile=p.For(id);
                    key=key.Substring(dot+1);
                }
                int delay;
                switch(key) {
                    case "DelaySeconds":
                        if(int.TryParse(fields[1],out delay) && Array.IndexOf(Delays,delay)>=0) profile.Delay=delay;
                        break;
                    case "AutoHide":
                        if(bool.TryParse(fields[1],out flag)) profile.AutoHide=flag;
                        break;
                    case "Dim":
                        if(bool.TryParse(fields[1],out flag)) profile.Dim=flag;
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
            var lines=new List<string>{"Paused="+Paused,"CheckUpdates="+CheckUpdates};
            foreach(var pair in profiles) {
                string prefix=pair.Key+".";
                lines.Add(prefix+"DelaySeconds="+pair.Value.Delay);
                lines.Add(prefix+"AutoHide="+pair.Value.AutoHide);
                lines.Add(prefix+"Dim="+pair.Value.Dim);
            }
            File.WriteAllLines(temp,lines,Encoding.UTF8);
            if(File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally {if(File.Exists(temp)) File.Delete(temp);}
    }
}
