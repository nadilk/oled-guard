using System;
using System.Diagnostics;
using System.Windows.Forms;

internal sealed class UpdateMenu : IDisposable {
    readonly Control owner;
    readonly NotifyIcon tray;
    readonly Preferences prefs;
    readonly Timer timer=new Timer();
    readonly ToolStripMenuItem menu=new ToolStripMenuItem("Обновления · "+Release.Current);
    readonly ToolStripMenuItem check=new ToolStripMenuItem("Проверить сейчас");
    readonly ToolStripMenuItem result=new ToolStripMenuItem {Enabled=false,Visible=false};
    readonly ToolStripMenuItem install=new ToolStripMenuItem();
    readonly ToolStripMenuItem automatic=new ToolStripMenuItem("Проверять автоматически");
    Release available;
    bool busy,disposed;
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
        menu.DropDownItems.Add("Релизы на GitHub",null,delegate {
            try {Process.Start(Release.Page);}
            catch(Exception e) {Notify(e.Message,true);}
        });
        timer.Tick+=delegate {timer.Interval=86400000;Check(false);};
    }
    internal void Start() {
        timer.Stop();
        if(prefs.CheckUpdates) {timer.Interval=15000;timer.Start();}
    }
    void Notify(string message,bool error=false) {
        tray.ShowBalloonTip(5500,"OLED Guard",message,error?ToolTipIcon.Warning:ToolTipIcon.Info);
    }
    void Run(string label,Func<Action> work,bool manual) {
        if(busy || disposed) return;
        busy=true;
        menu.Text=label;
        check.Enabled=install.Enabled=false;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            Action done;
            try {done=work();}
            catch(Exception e) {
                done=delegate {
                    result.Text="Ошибка подключения или проверки";
                    result.Visible=true;
                    if(manual) Notify("Не удалось выполнить обновление. "+e.Message,true);
                    else timer.Interval=3600000;
                };
            }
            try {
                owner.BeginInvoke((Action)delegate {
                    if(disposed) return;
                    busy=false;
                    check.Enabled=install.Enabled=true;
                    menu.Text="Обновления · "+Release.Current;
                    done();
                });
            } catch(InvalidOperationException) {}
        });
    }
    void Check(bool manual) {
        Run("Проверка обновлений…",delegate {
            Release.CleanCache();
            var latest=Release.Latest();
            return delegate {
                if(!manual && !prefs.CheckUpdates) return;
                result.Visible=true;
                if(latest.Version>Release.Current) {
                    result.Text="Доступна версия "+latest.Version;
                    bool changed=available==null || latest.Version!=available.Version;
                    available=latest;
                    install.Text="Обновить до "+latest.Version+"…";
                    install.Visible=true;
                    if(manual || changed) Notify("Доступна версия "+latest.Version+". Обновление можно установить из меню в трее.");
                } else {
                    result.Text="Установлена актуальная версия";
                    install.Visible=false;available=null;
                    if(manual) Notify("Установлена актуальная версия "+Release.Current+".");
                }
            };
        },manual);
    }
    void BeginInstall() {
        var release=available;
        if(busy || release==null || MessageBox.Show("Скачать OLED Guard "+release.Version+
            " с GitHub и перезапустить приложение?\n\nНастройки сохранятся.","OLED Guard",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes || disposed) return;
        Run("Загрузка обновления…",delegate {
            string path=release.Download();
            return delegate {
                try {release.Install(path);}
                catch(Exception e) {Notify("Не удалось установить обновление. "+e.Message,true);}
            };
        },true);
    }
    public void Dispose() {disposed=true;timer.Dispose();}
}
