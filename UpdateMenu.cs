using System;
using System.Diagnostics;
using System.Windows.Forms;

internal sealed class UpdateMenu : IDisposable {
    readonly Control owner;
    readonly NotifyIcon tray;
    readonly Preferences prefs;
    readonly Timer timer=new Timer();
    readonly ToolStripMenuItem menu=new ToolStripMenuItem();
    readonly ToolStripMenuItem check=new ToolStripMenuItem();
    readonly ToolStripMenuItem result=new ToolStripMenuItem {Enabled=false,Visible=false};
    readonly ToolStripMenuItem install=new ToolStripMenuItem();
    readonly ToolStripMenuItem automatic=new ToolStripMenuItem();
    readonly ToolStripMenuItem github=new ToolStripMenuItem();
    Release available;
    bool busy,disposed,downloading,failed,hasResult;
    internal UpdateMenu(Control owner,NotifyIcon tray,ContextMenuStrip parent,Preferences prefs,Action save) {
        this.owner=owner;this.tray=tray;this.prefs=prefs;
        install.Visible=false;
        install.Click+=delegate {BeginInstall();};
        parent.Items.Add(install);
        parent.Items.Add(menu);
        menu.DropDownItems.Add(result);
        menu.DropDownItems.Add(check);
        check.Click+=delegate {Check(true);};
        menu.DropDownItems.Add(automatic);
        automatic.Checked=prefs.CheckUpdates;
        automatic.CheckOnClick=true;
        automatic.Click+=delegate {
            prefs.CheckUpdates=automatic.Checked;
            save();Start();
        };
        menu.DropDownItems.Add(github);
        github.Click+=delegate {
            try {Process.Start(Release.Page);}
            catch(Exception e) {Notify(e.Message,true);}
        };
        timer.Tick+=delegate {timer.Interval=86400000;Check(false);};
    }
    internal void Start() {
        timer.Stop();
        if(prefs.CheckUpdates) {timer.Interval=15000;timer.Start();}
    }
    void Notify(string message,bool error=false) {
        tray.ShowBalloonTip(5500,Edition.Name,message,error?ToolTipIcon.Warning:ToolTipIcon.Info);
    }
    internal void RefreshLanguage() {
        menu.Text=!busy?Ui.T("Updates · ","Обновления · ")+Release.Current:
            downloading?Ui.T("Downloading update…","Загрузка обновления…"):Ui.T("Checking for updates…","Проверка обновлений…");
        check.Text=Ui.T("Check now","Проверить сейчас");
        automatic.Text=Ui.T("Check automatically","Проверять автоматически");
        github.Text=Ui.T("Releases on GitHub","Релизы на GitHub");
        result.Visible=hasResult;
        result.Text=failed?Ui.T("Connection or verification failed","Ошибка подключения или проверки"):
            available==null?Ui.T("You're up to date","Установлена актуальная версия"):AvailableText(available);
        install.Visible=available!=null;
        if(available!=null) install.Text=Ui.T("Update to ","Обновить до ")+available.Version+"…";
    }
    static string AvailableText(Release release) {
        return String.Format(Ui.T("Version {0} is available","Доступна версия {0}"),release.Version);
    }
    void Run(bool download,Func<Action> work,bool manual) {
        if(busy || disposed) return;
        busy=true;
        downloading=download;
        RefreshLanguage();
        check.Enabled=install.Enabled=false;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            Action done;
            try {done=work();}
            catch(Exception e) {
                done=delegate {
                    failed=hasResult=true;
                    if(manual) Notify(Ui.T("Update failed. ","Не удалось выполнить обновление. ")+e.Message,true);
                    else timer.Interval=3600000;
                };
            }
            try {
                owner.BeginInvoke((Action)delegate {
                    if(disposed) return;
                    busy=false;
                    check.Enabled=install.Enabled=true;
                    done();
                    RefreshLanguage();
                });
            } catch(InvalidOperationException) {}
        });
    }
    void Check(bool manual) {
        Run(false,delegate {
            Release.CleanCache();
            var latest=Release.Latest();
            return delegate {
                if(!manual && !prefs.CheckUpdates) return;
                hasResult=true;
                failed=false;
                if(latest.Version>Release.Current) {
                    bool changed=available==null || latest.Version!=available.Version;
                    available=latest;
                    if(manual || changed) Notify(AvailableText(latest)+Ui.T(". Install it from the tray menu.",". Обновление можно установить из меню в трее."));
                } else {
                    available=null;
                    if(manual) Notify(String.Format(Ui.T(Edition.Name+" {0} is up to date.","Установлена актуальная версия {0}."),Release.Current));
                }
            };
        },manual);
    }
    void BeginInstall() {
        var release=available;
        if(busy || release==null || MessageBox.Show(String.Format(Ui.T(
            "Download {0} {1} from GitHub and restart the app?\n\nYour settings will be kept.",
            "Скачать {0} {1} с GitHub и перезапустить приложение?\n\nНастройки сохранятся."),Edition.Name,release.Version),Edition.Name,
            MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes || disposed) return;
        Run(true,delegate {
            string path=release.Download();
            return delegate {
                try {release.Install(path);}
                catch(Exception e) {Notify(Ui.T("Could not install the update. ","Не удалось установить обновление. ")+e.Message,true);}
            };
        },true);
    }
    public void Dispose() {disposed=true;timer.Dispose();}
}
