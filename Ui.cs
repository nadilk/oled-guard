using System.Globalization;

// Both languages ship in the portable executable. Resolve text at display
// time so changing languages never needs to restart a monitor session.
internal static class Ui {
    internal static string Language {get;private set;}
    internal static string Resolve(string setting,CultureInfo windows) {
        if(setting=="en" || setting=="ru") return setting;
        return windows.TwoLetterISOLanguageName=="ru"?"ru":"en";
    }
    internal static void Use(string setting) {
        Language=Resolve(setting,CultureInfo.CurrentUICulture);
    }
    internal static string T(string en,string ru) {return Language=="ru"?ru:en;}
    internal static string YesNo(bool value) {return value?T("yes","да"):T("no","нет");}
    internal static string Waiting {get{return T("Waiting for display","Ожидание экрана");}}
    internal static string Paused {get{return T("Protection paused","Защита приостановлена");}}
    internal static string Login {get{return T("Start at sign-in","Запускать при входе в систему");}}
    internal static string Milliseconds(int ms) {return ms+T(" ms"," мс");}
    internal static string Primary {get{return T(" (primary)"," (основной)");}}
    internal static string BuiltIn {get{return T("Built-in display","Встроенный");}}
    internal static string Monitor {get{return T("Monitor","Монитор");}}
}

internal enum DisplayState {
    Analyzing, InUse, Waiting, DesktopUnavailable, CaptureUnavailable, Confirming,
    Moving, CheckingDisplay, PowerChanged, CaptureExclusionFailed, CheckingSize, Countdown, Protected
}
