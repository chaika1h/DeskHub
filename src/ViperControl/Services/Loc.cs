using System.Globalization;
using System.Windows;
using ViperControl.Core;

namespace ViperControl.Services;

public enum AppLanguage
{
    System,
    English,
    Turkish,
}

/// <summary>
/// UI text in English and Turkish. "System" follows the Windows display language.
/// XAML reads strings as {DynamicResource S.Key}, so switching updates open windows live;
/// code uses <see cref="T"/> and <see cref="F"/>.
/// </summary>
internal static class Loc
{
    private static readonly Dictionary<string, (string En, string Tr)> Strings = new()
    {
        // Window
        ["Battery"] = ("Battery", "Pil"),
        ["Connected"] = ("Connected", "Bağlı"),
        ["LookingForMouse"] = ("Looking for the mouse…", "Fare aranıyor…"),
        ["Reading"] = ("Reading from the mouse…", "Fareden okunuyor…"),
        ["Refresh"] = ("Refresh", "Yenile"),
        ["Dismiss"] = ("Dismiss", "Kapat"),
        ["Sensitivity"] = ("Sensitivity", "Hassasiyet"),
        ["DpiStages"] = ("DPI stages", "DPI kademeleri"),
        ["ActiveStage"] = ("Active stage", "Etkin kademe"),
        ["StageColour"] = ("Indicator colour on the mouse for this stage", "Faredeki bu kademenin gösterge rengi"),
        ["DpiHint"] = ("DPI, or X x Y such as 800 x 1600", "DPI ya da 800 x 1600 gibi X x Y"),
        ["RemoveStage"] = ("Remove stage", "Kademeyi kaldır"),
        ["AddStage"] = ("Add stage", "Kademe ekle"),
        ["Undo"] = ("Undo", "Geri al"),
        ["Save"] = ("Save", "Kaydet"),
        ["PollingRate"] = ("Polling rate", "Yoklama hızı"),
        ["Power"] = ("Power", "Güç"),
        ["BatteryType"] = ("Battery type", "Pil türü"),
        ["BatteryTypeHint"] = ("Match the AA cell in the mouse", "Faredeki AA pilin türünü seçin"),
        ["SleepAfter"] = ("Sleep after", "Uykuya geçme süresi"),
        ["LowBatteryWarning"] = ("Low-battery warning", "Düşük pil uyarısı"),
        ["App"] = ("App", "Uygulama"),
        ["Theme"] = ("Theme", "Tema"),
        ["Language"] = ("Language", "Dil"),
        ["ShowDpiOnScreen"] = ("Show DPI on screen", "DPI'ı ekranda göster"),
        ["OpenEventLog"] = ("Not appearing? Open event log", "Görünmüyor mu? Olay günlüğünü aç"),
        ["On"] = ("On", "Açık"),
        ["LowBatteryNotification"] = ("Low-battery notification", "Düşük pil bildirimi"),
        ["StartWithWindows"] = ("Start with Windows", "Windows ile başlat"),

        // Choices
        ["Alkaline"] = ("Alkaline", "Alkalin"),
        ["Rechargeable"] = ("Rechargeable (NiMH)", "Şarj edilebilir (NiMH)"),
        ["Lithium"] = ("Lithium", "Lityum"),
        ["UseSystemSetting"] = ("Use system setting", "Sistem ayarını kullan"),
        ["Light"] = ("Light", "Açık"),
        ["Dark"] = ("Dark", "Koyu"),
        ["OneMinute"] = ("1 minute", "1 dakika"),
        ["Minutes"] = ("{0} minutes", "{0} dakika"),
        ["Percent"] = ("{0}%", "%{0}"),
        ["Stage"] = ("Stage {0}", "Kademe {0}"),

        // Messages
        ["StageInvalid"] = ("Stage {0}: enter a number such as 800, or two such as 800 x 1600.",
                            "Kademe {0}: 800 gibi bir sayı ya da 800 x 1600 gibi iki sayı girin."),
        ["KeepOneStage"] = ("Keep at least one stage.", "En az bir kademe bırakın."),
        ["StagesSaved"] = ("DPI stages saved to the mouse.", "DPI kademeleri fareye kaydedildi."),
        ["PollingSet"] = ("Polling rate set to {0}.", "Yoklama hızı {0} olarak ayarlandı."),
        ["SleepSet"] = ("The mouse now sleeps after {0}.", "Fare artık {0} sonra uykuya geçecek."),
        ["LowBatterySet"] = ("Low-battery warning set to {0}.", "Düşük pil uyarısı {0} olarak ayarlandı."),
        ["BatteryTypeSet"] = ("Battery type set to {0}.", "Pil türü {0} olarak ayarlandı."),
        ["SomeUnreadable"] = ("Some settings couldn't be read. Press refresh to try again.",
                              "Bazı ayarlar okunamadı. Yeniden denemek için yenileyin."),
        ["NoEventsYet"] = ("No events logged yet. The log is created when the app starts with the receiver plugged in.",
                           "Henüz olay kaydedilmedi. Günlük, uygulama alıcı takılıyken başladığında oluşturulur."),
        ["StartupFailed"] = ("Couldn't change the startup setting: {0}", "Başlangıç ayarı değiştirilemedi: {0}"),

        // Status and errors
        ["StatusAsleep"] = ("Mouse asleep or out of range", "Fare uykuda ya da menzil dışında"),
        ["StatusNoReceiver"] = ("Receiver not plugged in", "Alıcı takılı değil"),
        ["StatusBusy"] = ("Receiver busy: close Razer Synapse", "Alıcı meşgul: Razer Synapse'i kapatın"),
        ["StatusError"] = ("Couldn't read the mouse", "Fare okunamadı"),
        ["ErrNotResponding"] = ("The mouse isn't answering. It may be asleep (move it to wake it), switched off, or its battery is flat.",
                                "Fare yanıt vermiyor. Uykuda olabilir (uyandırmak için hareket ettirin), kapalı olabilir ya da pili bitmiş olabilir."),
        ["ErrNoReceiver"] = ("No Viper V3 HyperSpeed receiver found. Plug in the USB receiver.",
                             "Viper V3 HyperSpeed alıcısı bulunamadı. USB alıcıyı takın."),
        ["ErrIo"] = ("Couldn't talk to the receiver. Close Razer Synapse and other mouse tools, then try again.",
                     "Alıcıyla iletişim kurulamadı. Razer Synapse'i ve diğer fare araçlarını kapatıp yeniden deneyin."),
        ["ErrRejected"] = ("The mouse rejected this setting.", "Fare bu ayarı reddetti."),
        ["ErrNotSupported"] = ("The mouse doesn't support this setting.", "Fare bu ayarı desteklemiyor."),
        ["ErrInvalidReply"] = ("The mouse sent an unexpected reply. Close Razer Synapse and other mouse tools, then try again.",
                               "Fare beklenmeyen bir yanıt verdi. Razer Synapse'i ve diğer fare araçlarını kapatıp yeniden deneyin."),
        ["ErrReadback"] = ("The mouse didn't keep the new value, so the previous one was put back.",
                           "Fare yeni değeri kaydetmedi; önceki değer geri yüklendi."),

        // Install, update, uninstall
        ["InstallTitle"] = ("Install on this PC", "Bu bilgisayara yükle"),
        ["UpdateTitle"] = ("Update the installed app", "Yüklü uygulamayı güncelle"),
        ["InstallHint"] = ("Adds Viper Control to the Start menu and to Settings → Apps.",
                           "Viper Control'ü Başlat menüsüne ve Ayarlar → Uygulamalar'a ekler."),
        ["InstallButton"] = ("Install", "Yükle"),
        ["UpdateButton"] = ("Update", "Güncelle"),
        ["InstallFailed"] = ("Couldn't install: {0}", "Yüklenemedi: {0}"),
        ["UpdatePrompt"] = ("Viper Control is already installed and running. Update it to this version?",
                            "Viper Control zaten yüklü ve çalışıyor. Bu sürüme güncellensin mi?"),
        ["UninstallPrompt"] = ("Remove Viper Control and its settings from this PC?",
                               "Viper Control ve ayarları bu bilgisayardan kaldırılsın mı?"),
        ["CloseRunningFailed"] = ("Viper Control is still running. Exit it from the tray icon and try again.",
                                  "Viper Control hâlâ çalışıyor. Bildirim alanındaki simgeden çıkıp yeniden deneyin."),

        // Tray and notification
        ["TrayBattery"] = ("Battery {0}%", "Pil %{0}"),
        ["TrayLastSeen"] = (" (last seen {0}%)", " (son okunan %{0})"),
        ["TrayOpen"] = ("Open Viper Control", "Viper Control'ü aç"),
        ["TrayCheck"] = ("Check battery now", "Pili şimdi kontrol et"),
        ["TrayExit"] = ("Exit", "Çıkış"),
        ["LowBatteryTitle"] = ("Mouse battery low", "Fare pili azaldı"),
        ["LowBatteryText"] = ("Your Viper V3 HyperSpeed is at {0}%. Time for a fresh AA battery.",
                              "Viper V3 HyperSpeed pili %{0}. Yeni bir AA pil takma zamanı."),
    };

    private static readonly ResourceDictionary Resources = new();
    private static bool _attached;

    public static bool IsTurkish { get; private set; }

    /// <summary>Raised after the language changes, for text built in code.</summary>
    public static event EventHandler? Changed;

    public static void Apply(AppLanguage choice)
    {
        IsTurkish = choice switch
        {
            AppLanguage.Turkish => true,
            AppLanguage.English => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr",
        };

        foreach (var (key, value) in Strings)
        {
            Resources["S." + key] = IsTurkish ? value.Tr : value.En;
        }
        if (!_attached && Application.Current is { } app)
        {
            app.Resources.MergedDictionaries.Add(Resources);
            _attached = true;
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static string T(string key) =>
        Strings.TryGetValue(key, out var value) ? (IsTurkish ? value.Tr : value.En) : key;

    public static string F(string key, params object[] args) =>
        string.Format(IsTurkish ? new CultureInfo("tr-TR") : CultureInfo.InvariantCulture, T(key), args);

    public static string Percent(int value) => F("Percent", value);

    public static string Minutes(int minutes) => minutes == 1 ? T("OneMinute") : F("Minutes", minutes);

    /// <summary>A plain-language explanation for a device error, in the current language.</summary>
    public static string Error(ViperException error, bool receiverPresent) => error.Kind switch
    {
        ViperErrorKind.NotResponding => T("ErrNotResponding"),
        ViperErrorKind.Io when !receiverPresent => T("ErrNoReceiver"),
        ViperErrorKind.Io => T("ErrIo"),
        ViperErrorKind.Rejected => T("ErrRejected"),
        ViperErrorKind.NotSupported => T("ErrNotSupported"),
        ViperErrorKind.ReadbackMismatch => T("ErrReadback"),
        _ => T("ErrInvalidReply"),
    };
}
