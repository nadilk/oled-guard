using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class Release {
    internal static readonly Version Current=Version.Parse(Application.ProductVersion);
    const string Repository="nadilk/oled-guard";
    internal const string Page="https://github.com/"+Repository+"/releases";
    internal static string SetupArgs {get{return "/SILENT /NORESTART /LANG="+Ui.Language+" /OLEDUPDATE=1";}}
    internal Version Version {get;private set;}
    internal string Url {get;private set;}
    internal string Digest {get;private set;}
    internal int Size {get;private set;}
    internal bool Portable {get;private set;}

    public sealed class Metadata {
        public string tag_name {get;set;}
        public bool? draft {get;set;}
        public bool? prerelease {get;set;}
        public Asset[] assets {get;set;}
    }
    public sealed class Asset {
        public string name {get;set;}
        public string digest {get;set;}
        public string browser_download_url {get;set;}
        public int size {get;set;}
    }
    internal static bool Installed {
        get {
            const string key=@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\{CFDB4C37-8B42-4794-BAD3-D3909A5BFE69}_is1";
            return String.Equals(Registry.GetValue(key,"DisplayIcon",null) as string,
                Application.ExecutablePath,StringComparison.OrdinalIgnoreCase);
        }
    }
    internal static Release Parse(string json,bool portable) {
        var data=new JavaScriptSerializer().Deserialize<Metadata>(json);
        Version v;
        if(data==null || data.draft!=false || data.prerelease!=false || data.assets==null ||
            !Regex.IsMatch(data.tag_name??"",@"\Av[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Version.TryParse(data.tag_name.Substring(1),out v) || "v"+v!=data.tag_name)
            throw new InvalidDataException(Ui.T("Invalid release information.","Неверные данные релиза."));
        string name=portable?"OLED-Guard.exe":"OLED-Guard-Setup-"+v+"-x64.exe";
        string url=Page+"/download/v"+v+"/"+name;
        var matches=Array.FindAll(data.assets,a=>a!=null && a.name==name);
        if(matches.Length!=1 || matches[0].browser_download_url!=url ||
            !Regex.IsMatch(matches[0].digest??"",@"\Asha256:[0-9a-f]{64}\z") ||
            matches[0].size<=0 || matches[0].size>64*1024*1024)
            throw new InvalidDataException(Ui.T("No matching file with a checksum was found.","Нет подходящего файла с контрольной суммой."));
        return new Release {Version=v,Portable=portable,Size=matches[0].size,Url=url,
            Digest=matches[0].digest.Substring(7)};
    }
    static void Fetch(string url,Stream output,int limit) {
        var uri=new Uri(url);
        for(int i=0;i<4;i++) {
            if(uri.Scheme!="https" || !uri.IsDefaultPort ||
                (uri.Host!="api.github.com" && uri.Host!="github.com" && uri.Host!="release-assets.githubusercontent.com"))
                throw new InvalidDataException(Ui.T("Unexpected download URL.","Неожиданный адрес загрузки."));
            var request=(HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent="OLED-Guard/"+Current;
            request.AllowAutoRedirect=false;
            request.Timeout=request.ReadWriteTimeout=20000;
            using(var response=(HttpWebResponse)request.GetResponse()) {
                int code=(int)response.StatusCode;
                if(code==301 || code==302 || code==303 || code==307 || code==308) {
                    uri=new Uri(uri,response.Headers["Location"]);continue;
                }
                if(code!=200 || response.ContentLength>limit) throw new InvalidDataException(Ui.T("Download failed.","Ошибка загрузки."));
                using(var stream=response.GetResponseStream()) {
                    var buf=new byte[65536];
                    int n;
                    while((n=stream.Read(buf,0,buf.Length))>0) {
                        limit-=n;
                        if(limit<0) throw new InvalidDataException(Ui.T("File size limit exceeded.","Превышен размер файла."));
                        output.Write(buf,0,n);
                    }
                }
                return;
            }
        }
        throw new InvalidDataException(Ui.T("Too many redirects.","Слишком много перенаправлений."));
    }
    internal static Release Latest() {
        ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
        using(var buffer=new MemoryStream()) {
            Fetch("https://api.github.com/repos/"+Repository+"/releases/latest",buffer,1048576);
            return Parse(Encoding.UTF8.GetString(buffer.ToArray()),!Installed);
        }
    }
    internal static bool Matches(Stream file,int size,string digest) {
        if(file.Length!=size) return false;
        file.Position=0;
        using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","").ToLowerInvariant()==digest;
    }
    internal string Download() {
        string folder=Portable?Application.StartupPath:Path.Combine(Path.GetDirectoryName(Preferences.FilePath),"Updates");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"OLED-Update-"+Guid.NewGuid().ToString("N")+".exe");
        using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)) {
            try {
                Fetch(Url,output,Size);
                if(!Matches(output,Size,Digest)) throw new InvalidDataException(Ui.T("Checksum mismatch.","Контрольная сумма не совпадает."));
            } catch {output.Close();File.Delete(path);throw;}
        }
        return path;
    }
    internal void Install(string path) {
        if(Version<=Current || Installed==Portable) throw new InvalidOperationException(Ui.T("Check for updates again.","Повторите проверку обновлений."));
        using(var input=File.OpenRead(path)) {
            if(!Matches(input,Size,Digest)) throw new InvalidDataException(Ui.T("Could not verify the update.","Не удалось проверить обновление."));
            if(!Portable) {
                Process.Start(new ProcessStartInfo(path,SetupArgs) {UseShellExecute=false,
                    WorkingDirectory=Path.GetDirectoryName(path)});
                return;
            }
        }
        string exe=Application.ExecutablePath;
        string backup=exe+".previous";
        File.Replace(path,exe,backup);
        try {
            Process.Start(new ProcessStartInfo(exe,"--restart "+Process.GetCurrentProcess().Id) {
                UseShellExecute=false,WorkingDirectory=Application.StartupPath});
        } catch {File.Replace(backup,exe,null);throw;}
        Application.ExitThread();
    }
    internal static void CleanCache() {
        string folder=Path.Combine(Path.GetDirectoryName(Preferences.FilePath),"Updates");
        try {
            if(!Directory.Exists(folder)) return;
            foreach(string f in Directory.GetFiles(folder,"OLED-Update-*.exe"))
                if(Regex.IsMatch(Path.GetFileName(f),@"\AOLED-Update-[a-f0-9]{32}\.exe\z") &&
                    File.GetLastWriteTimeUtc(f)<DateTime.UtcNow.AddDays(-1)) File.Delete(f);
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
    }
}
