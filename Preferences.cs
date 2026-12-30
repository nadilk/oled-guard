using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

internal sealed class Preferences {
    internal static readonly int[] Delays={10,30,60,180,300,600};
    internal static readonly int[] PointerDelays={100,200,400,500,1000};
    internal static readonly int[] ShadeLevels={60,70,75,80,85,90,95};
    internal static string FilePath {
        get {
            string folder=Edition.Portable?System.Windows.Forms.Application.StartupPath:
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OLED-Guard");
            return Path.Combine(folder,"settings.ini");
        }
    }
    internal readonly HashSet<string> Selected=new HashSet<string>{"Internal"};
    internal string Language="auto";
    internal int Delay=180;
    internal int PointerDelayMs=500;
    internal int ShadeOpacity;
    internal bool Paused,CheckUpdates=true,AutoHide=true;
    internal bool HideBar(string id) {return AutoHide && Selected.Contains(id);}
    static bool ValidId(string id) {
        return id=="Internal" || System.Text.RegularExpressions.Regex.IsMatch(id,"^[A-F0-9]{64}$");
    }
    internal static Preferences Read(string path,bool quick=false) {
        var p=new Preferences();
        if(quick) p.Delay=10;
        if(!File.Exists(path)) return p;
        try {
            var lines=File.ReadAllLines(path);
            // 1.1.0 stored settings per display. Keep the old dimming selection.
            var delays=new Dictionary<string,int>();
            var hidden=new HashSet<string>();
            bool legacy=false,hasOpacity=false;
            int legacyOpacity=0;
            foreach(string line in lines) {
                string[] fields=line.Split('=');
                if(fields.Length!=2) continue;
                var key=fields[0].Trim();
                string value=fields[1].Trim();
                bool flag;
                int delay;
                int dot=key.IndexOf('.');
                if(dot>=0) {
                    string id=key.Substring(0,dot);
                    if(!ValidId(id)) continue;
                    string setting=key.Substring(dot+1);
                    if(setting=="Dim" && bool.TryParse(value,out flag)) {
                        legacy=true;
                        if(flag) p.Selected.Add(id); else p.Selected.Remove(id);
                    }
                    if(setting=="AutoHide" && bool.TryParse(value,out flag) && flag) hidden.Add(id);
                    if(setting=="DelaySeconds" && int.TryParse(value,out delay) &&
                        Array.IndexOf(Delays,delay)>=0) delays[id]=delay;
                    continue;
                }
                switch(key) {
                    case "Language":
                        if(value=="en" || value=="ru" || value=="auto") p.Language=value;
                        break;
                    case "ShadeOpacity":
                        int opacity;
                        if(int.TryParse(value,out opacity) && (opacity==0 || Array.IndexOf(ShadeLevels,opacity)>=0)) {
                            p.ShadeOpacity=opacity;
                            hasOpacity=true;
                        }
                        break;
                    case "Brightness":
                        int level;
                        if(int.TryParse(value,out level) && (level==5 || level==10 || level==15 || level==20))
                            legacyOpacity=100-level;
                        break;
                    case "Monitors":
                        p.Selected.Clear();
                        foreach(var id in value.Split(',')) if(ValidId(id)) p.Selected.Add(id);
                        break;
                    case "DelaySeconds":
                        if(int.TryParse(value,out delay) && Array.IndexOf(Delays,delay)>=0) p.Delay=delay;
                        break;
                    case "PointerDelayMs":
                        if(int.TryParse(value,out delay) && Array.IndexOf(PointerDelays,delay)>=0) p.PointerDelayMs=delay;
                        break;
                    case "Paused":
                        if(bool.TryParse(value,out flag)) p.Paused=flag;
                        break;
                    case "CheckUpdates":
                        if(bool.TryParse(value,out flag)) p.CheckUpdates=flag;
                        break;
                    case "AutoHide":
                        if(bool.TryParse(value,out flag)) p.AutoHide=flag;
                        break;
                }
            }
            if(!hasOpacity) p.ShadeOpacity=legacyOpacity;
            if(legacy) {
                // Prefer the laptop, then the first selected external display.
                if(p.Selected.Contains("Internal") && delays.ContainsKey("Internal")) p.Delay=delays["Internal"];
                else foreach(var id in p.Selected) {
                    if(!delays.ContainsKey(id)) continue;
                    p.Delay=delays[id];
                    break;
                }
                // Never start hiding a previously visible taskbar during migration.
                p.AutoHide=p.Selected.Count>0 && p.Selected.IsSubsetOf(hidden);
            }
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
        return p;
    }
    internal void Save(string path) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            string[] lines={"Paused="+Paused,"CheckUpdates="+CheckUpdates,
                "Monitors="+String.Join(",",Selected),"DelaySeconds="+Delay,"AutoHide="+AutoHide,
                "PointerDelayMs="+PointerDelayMs,"ShadeOpacity="+ShadeOpacity,"Language="+Language};
            File.WriteAllLines(temp,lines,Encoding.UTF8);
            if(File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally {if(File.Exists(temp)) File.Delete(temp);}
    }
}
