using System.Globalization;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;

namespace DeskHub.Services;

public enum AppLanguage
{
    System,
    English,
    Turkish,
}

/// <summary>
/// UI text in English and Turkish. "System" follows the Windows display language.
/// XAML reads strings as {DynamicResource S.Key} (filled in by UiResources), so switching updates
/// open windows live; code uses <see cref="T"/> and <see cref="F"/>.
/// </summary>
internal static class Loc
{
    private static readonly Dictionary<string, (string En, string Tr)> Strings = new()
    {
        // Navigation & Home
        ["NavHome"] = ("Home", "Ana Sayfa"),
        ["NavViper"] = ("Viper V3 HyperSpeed", "Viper V3 HyperSpeed"),
        ["NavCmf"] = ("CMF Headphone Pro", "CMF Headphone Pro"),
        ["NavBuds"] = ("Galaxy Buds 2", "Galaxy Buds 2"),
        ["NavSettings"] = ("Settings", "Ayarlar"),
        ["HomeTitle"] = ("Home", "Ana Sayfa"),
        ["HomeSubtitle"] = ("All your connected desk peripherals at a glance", "Bağlı tüm masaüstü çevre birimleriniz tek bakışta"),
        ["ToggleMenu"] = ("Toggle navigation", "Menüyü aç/kapat"),
        ["QuickControls"] = ("Quick audio control", "Hızlı ses kontrolü"),
        ["NoAudioConnected"] = ("Connect your headphones or earbuds in Windows Bluetooth for quick ANC controls.",
                                "Hızlı ANC kontrolü için kulaklığınızı Windows Bluetooth ile bağlayın."),
        ["Features"] = ("Features", "Özellikler"),
        ["Disconnected"] = ("Disconnected", "Bağlı değil"),
        ["NotPaired"] = ("Not paired in Windows Bluetooth", "Windows Bluetooth'ta eşleşmemiş"),
        ["Connecting"] = ("Connecting…", "Bağlanıyor…"),
        ["Charging"] = ("Charging", "Şarj oluyor"),
        ["Disconnect"] = ("Disconnect", "Bağlantıyı kes"),
        ["DisconnectedToast"] = ("Disconnected from Windows.", "Windows bağlantısı kesildi."),
        ["DisconnectFailed"] = ("Couldn't disconnect the Bluetooth link.", "Bluetooth bağlantısı kesilemedi."),

        // Common / Mouse Window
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
        ["ShowAncOnScreen"] = ("Show ANC mode on screen", "ANC modunu ekranda göster"),
        ["ShowAncOnScreenHint"] = ("Pop up when changed via hotkey or headset buttons", "Kısayol ya da kulaklık tuşlarıyla değiştiğinde göster"),
        ["ShowConnectOnScreen"] = ("Show headset connect popup", "Kulaklık bağlantı bildirimi göster"),
        ["AncHotkey"] = ("ANC cycle shortcut (Ctrl+Alt+A)", "ANC değiştirme kısayolu (Ctrl+Alt+A)"),
        ["AncHotkeyHint"] = ("Cycles noise control on the active headphones or earbuds", "Bağlı kulaklık veya kulakiçinde gürültü modunu değiştirir"),
        ["TrayIconDisplay"] = ("Tray icon display", "Tepsi simgesi görünümü"),
        ["TrayIconDisplayHint"] = ("Show the DeskHub emblem or pin a device's battery %", "DeskHub simgesini ya da seçili cihazın pil yüzdesini göster"),
        ["TrayPinNone"] = ("DeskHub icon", "DeskHub simgesi"),
        ["AudioLowBattery"] = ("Headset low-battery warning", "Kulaklık düşük pil uyarısı"),
        ["OpenEventLog"] = ("DPI event log", "DPI olay günlüğü"),
        ["OpenDeviceLog"] = ("Open device log", "Cihaz günlüğünü aç"),
        ["NoDeviceLogYet"] = ("No device log has been written yet.", "Henüz cihaz günlüğü oluşturulmadı."),
        ["On"] = ("On", "Açık"),
        ["Off"] = ("Off", "Kapalı"),
        ["LowBatteryNotification"] = ("Low-battery notifications", "Düşük pil bildirimleri"),
        ["StartWithWindows"] = ("Start with Windows", "Windows ile başlat"),

        // Audio controls (CMF Headphone Pro & Galaxy Buds 2)
        ["NoiseControl"] = ("Noise control", "Gürültü kontrolü"),
        ["NoiseMode"] = ("Mode", "Mod"),
        ["AncOff"] = ("Off", "Kapalı"),
        ["AncTransparency"] = ("Transparency", "Şeffaflık"),
        ["AncAmbient"] = ("Ambient sound", "Ortam sesi"),
        ["AncAmbientShort"] = ("Ambient", "Ortam"),
        ["AncOn"] = ("Noise cancelling", "Gürültü engelleme"),
        ["AncShort"] = ("ANC", "ANC"),
        ["AncStrength"] = ("Noise cancelling strength", "Gürültü engelleme düzeyi"),
        ["AncHigh"] = ("ANC — High", "ANC — Yüksek"),
        ["AncMid"] = ("ANC — Mid", "ANC — Orta"),
        ["AncLow"] = ("ANC — Low", "ANC — Düşük"),
        ["AncAdaptive"] = ("ANC — Adaptive", "ANC — Uyarlanabilir"),
        ["StrengthLow"] = ("Low", "Düşük"),
        ["StrengthMid"] = ("Mid", "Orta"),
        ["StrengthHigh"] = ("High", "Yüksek"),
        ["StrengthAdaptive"] = ("Adaptive", "Uyarlanabilir"),
        ["Back"] = ("Back", "Geri"),
        ["AmbientVolume"] = ("Ambient sound volume", "Ortam sesi düzeyi"),
        ["LevelLow"] = ("Low", "Düşük"),
        ["LevelMedium"] = ("Medium", "Orta"),
        ["LevelHigh"] = ("High", "Yüksek"),
        ["Sound"] = ("Sound", "Ses"),
        ["Equalizer"] = ("Equalizer", "Ekolayzer"),
        ["EqBass"] = ("Bass", "Bas"),
        ["EqMid"] = ("Mid", "Orta"),
        ["EqTreble"] = ("Treble", "Tiz"),
        ["SpatialAudio"] = ("Spatial audio", "Uzamsal ses"),
        ["SpatialConcert"] = ("Concert", "Konser"),
        ["SpatialCinema"] = ("Cinema", "Sinema"),
        ["LowLatency"] = ("Low latency mode", "Düşük gecikme modu"),
        ["LowLatencyHint"] = ("Reduces wireless audio delay for games and video", "Oyun ve videolarda kablosuz ses gecikmesini azaltır"),
        ["GamingMode"] = ("Gaming mode", "Oyun modu"),
        ["GamingModeHint"] = ("Minimizes audio latency on Galaxy Buds 2", "Galaxy Buds 2'de ses gecikmesini en aza indirir"),
        ["PersonalSound"] = ("Personal sound", "Kişisel ses"),
        ["PersonalSoundHint"] = ("Uses the hearing profile saved in Nothing X", "Nothing X'te kaydedilen işitme profilini kullanır"),
        ["ControlsAndExtras"] = ("Controls & extras", "Kontroller ve ekler"),
        ["TouchpadLock"] = ("Block touches", "Dokunmaları engelle"),
        ["TouchpadLockHint"] = ("Prevents accidental taps while adjusting the earbuds", "Kulaklıkları düzeltirken yanlışlıkla dokunmayı önler"),
        ["AncOneEarbud"] = ("ANC with one earbud", "Tek kulaklıkla ANC"),
        ["AncOneEarbudHint"] = ("Allow noise cancelling when wearing a single earbud", "Yalnızca tek kulaklık takılıyken gürültü engellemeyi açar"),
        ["ExtraHighAmbient"] = ("Extra-loud ambient", "Ekstra yüksek ortam sesi"),
        ["AudioBalance"] = ("Audio balance", "Ses dengesi"),
        ["BalanceCenter"] = ("Center", "Orta"),
        ["TouchHoldLeft"] = ("Touch & hold (left)", "Basılı tut (sol)"),
        ["TouchHoldRight"] = ("Touch & hold (right)", "Basılı tut (sağ)"),
        ["TouchHoldNoise"] = ("Noise controls", "Gürültü kontrolü"),
        ["SwitchNoiseControls"] = ("Switch noise controls", "Gürültü kontrolleri arasında geçiş"),
        ["TouchHoldVolumeDown"] = ("Volume down", "Sesi azalt"),
        ["TouchHoldVolumeUp"] = ("Volume up", "Sesi artır"),
        ["TouchHoldVoice"] = ("Voice assistant", "Sesli asistan"),
        ["TouchHoldSpotify"] = ("Spotify", "Spotify"),
        ["OutsideDoubleTap"] = ("Double-tap earbud edge", "Kenara çift dokun"),
        ["OutsideDoubleTapHint"] = ("Double-tap outer edge of left/right bud for volume", "Ses düzeyi için sol/sağ kulaklık kenarına çift dokunun"),
        ["SeamlessConnection"] = ("Seamless earbud connection", "Kesintisiz bağlantı"),
        ["SeamlessConnectionHint"] = ("Switch quickly between paired devices without disconnecting", "Bağlantıyı kesmeden eşleşmiş cihazlar arasında hızlı geçin"),
        ["FindMyEarbuds"] = ("Find my earbuds", "Kulaklıklarımı bul"),
        ["FindMyEarbudsHint"] = ("Plays a loud chirp on both earbuds so you can locate them", "Kulaklıkları bulmak için yüksek bir bip sesi çalar"),
        ["StartBeep"] = ("Ring", "Çaldır"),
        ["StopBeep"] = ("Stop", "Durdur"),
        ["LeftBud"] = ("Left", "Sol"),
        ["RightBud"] = ("Right", "Sağ"),
        ["CaseBattery"] = ("Case", "Kutu"),
        ["Wearing"] = ("In ear", "Takılı"),
        ["Idle"] = ("Out of ear", "Çıkarılmış"),
        ["InCase"] = ("In case", "Kutuda"),
        ["BluetoothOfflineHint"] = ("Connect this device in Windows Bluetooth settings to adjust its controls.",
                                    "Kontrollerini ayarlamak için cihazı Windows Bluetooth ayarlarından bağlayın."),
        ["CommandFailed"] = ("Couldn't send setting to the device.", "Ayar cihaza gönderilemedi."),

        // EQ Preset names
        ["EqDirac"] = ("Dirac OPTEO", "Dirac OPTEO"),
        ["EqRock"] = ("Rock", "Rock"),
        ["EqElectronic"] = ("Electronic", "Elektronik"),
        ["EqPop"] = ("Pop", "Pop"),
        ["EqVocals"] = ("Enhance vocals", "Vokal güçlendirme"),
        ["EqClassical"] = ("Classical", "Klasik"),
        ["EqCustom"] = ("Custom", "Özel"),
        ["EqNormal"] = ("Normal", "Normal"),
        ["EqBassBoost"] = ("Bass boost", "Bas güçlendirme"),
        ["EqSoft"] = ("Soft", "Yumuşak"),
        ["EqDynamic"] = ("Dynamic", "Dinamik"),
        ["EqClear"] = ("Clear", "Net"),
        ["EqTrebleBoost"] = ("Treble boost", "Tiz güçlendirme"),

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
        ["InstallHint"] = ("Adds DeskHub to the Start menu and to Settings → Apps.",
                           "DeskHub'ı Başlat menüsüne ve Ayarlar → Uygulamalar'a ekler."),
        ["InstallButton"] = ("Install", "Yükle"),
        ["UpdateButton"] = ("Update", "Güncelle"),
        ["InstallFailed"] = ("Couldn't install: {0}", "Yüklenemedi: {0}"),
        ["UpdatePrompt"] = ("DeskHub is already installed and running. Update it to this version?",
                            "DeskHub zaten yüklü ve çalışıyor. Bu sürüme güncellensin mi?"),
        ["UninstallPrompt"] = ("Remove DeskHub and its settings from this PC?",
                               "DeskHub ve ayarları bu bilgisayardan kaldırılsın mı?"),
        ["CloseRunningFailed"] = ("DeskHub is still running. Exit it from the tray icon and try again.",
                                  "DeskHub hâlâ çalışıyor. Bildirim alanındaki simgeden çıkıp yeniden deneyin."),

        ["WindowFailed"] = ("DeskHub couldn't open its window. See device.log for details.",
                            "DeskHub penceresini açamadı. Ayrıntılar device.log dosyasında."),

        // Updates
        ["Updates"] = ("Updates", "Güncellemeler"),
        ["CurrentVersion"] = ("Version {0}", "Sürüm {0}"),
        ["AutoCheckUpdates"] = ("Check for updates automatically", "Güncellemeleri otomatik denetle"),
        ["AutoCheckUpdatesHint"] = ("Checks GitHub Releases on start-up for new versions", "Başlangıçta GitHub Releases'ta yeni sürümleri kontrol eder"),
        ["CheckForUpdates"] = ("Check now", "Şimdi denetle"),
        ["CheckingUpdates"] = ("Checking for updates…", "Güncellemeler denetleniyor…"),
        ["UpToDate"] = ("You're up to date.", "Güncel sürümü kullanıyorsunuz."),
        ["UpdateAvailable"] = ("DeskHub {0} is available", "DeskHub {0} kullanılabilir"),
        ["DownloadUpdate"] = ("Download & update", "İndir ve güncelle"),
        ["DownloadingUpdate"] = ("Downloading {0}%…", "İndiriliyor %{0}…"),
        ["UpdateCheckFailed"] = ("Couldn't check for updates: {0}", "Güncellemeler denetlenemedi: {0}"),
        ["UpdateDownloadFailed"] = ("Couldn't download the update: {0}", "Güncelleme indirilemedi: {0}"),
        ["UpdateChecksumFallback"] = ("Update checksum couldn't be verified — opened the GitHub release page instead.", "Güncelleme sağlama toplamı doğrulanamadı — bunun yerine GitHub sürüm sayfası açıldı."),
        ["Experimental"] = ("Experimental", "Deneysel"),
        ["ExperimentalHint"] = ("Not yet verified on real hardware. Share a redacted debug log if anything behaves unexpectedly.", "Henüz gerçek donanımda doğrulanmadı. Bir sorun olursa sansürlenmiş hata günlüğünü paylaşabilirsiniz."),
        ["DebugLog"] = ("Debug log", "Hata günlüğü"),
        ["DebugLogHint"] = ("Preview a privacy-redacted diagnostic report before copying", "Kopyalamadan önce gizlilik için sansürlenmiş tanılama raporunu önizleyin"),
        ["OpenDebugLog"] = ("View log", "Günlüğü aç"),
        ["IncludeRawFrames"] = ("Include raw protocol frames", "Ham protokol çerçevelerini ekle"),
        ["IncludeRawFramesWarning"] = ("Helpful for debugging experimental devices, but raw frames may contain your device's serial number.", "Deneysel cihazları incelemeye yardımcı olur, ancak ham çerçeveler cihazınızın seri numarasını içerebilir."),
        ["CopyToClipboard"] = ("Copy to clipboard", "Panoya kopyala"),
        ["CopiedDebugLog"] = ("Debug log copied to clipboard.", "Hata günlüğü panoya kopyalandı."),
        ["Close"] = ("Close", "Kapat"),

        // Tray and notifications
        ["TrayBattery"] = ("Battery {0}%", "Pil %{0}"),
        ["TrayLastSeen"] = (" (last seen {0}%)", " (son okunan %{0})"),
        ["TrayOpen"] = ("Open DeskHub", "DeskHub'ı aç"),
        ["TrayCheck"] = ("Refresh all devices", "Tüm cihazları yenile"),
        ["TrayExit"] = ("Exit", "Çıkış"),
        ["LowBatteryTitle"] = ("Mouse battery low", "Fare pili azaldı"),
        ["LowBatteryText"] = ("Your Viper V3 HyperSpeed is at {0}%. Time for a fresh AA battery.",
                              "Viper V3 HyperSpeed pili %{0}. Yeni bir AA pil takma zamanı."),
        ["HeadphoneLowBatteryTitle"] = ("Headset battery low", "Kulaklık pili azaldı"),
        ["HeadphoneLowBatteryText"] = ("Your CMF Headphone Pro is at {0}%.",
                                       "CMF Headphone Pro pil düzeyi %{0}."),
        ["DeviceLowBatteryText"] = ("{0} is at {1}%.", "{0} pil düzeyi %{1}."),
        ["BudsLowBatteryTitle"] = ("Earbuds battery low", "Kulaklık pili azaldı"),
        ["BudsLowBatteryText"] = ("{0} is at {1}%.", "{0} pil düzeyi %{1}."),

        // Dynamic multi-device & Add Device flow
        ["AddDevice"] = ("Add device", "Cihaz ekle"),
        ["AddDeviceTitle"] = ("Add a device", "Cihaz ekle"),
        ["AddDeviceSubtitle"] = ("Scan connected USB Razer mice and paired Windows Bluetooth devices.",
                                 "Bağlı USB Razer fareleri ve eşli Windows Bluetooth cihazlarını tara."),
        ["Rescan"] = ("Rescan", "Yeniden tara"),
        ["Scanning"] = ("Scanning for devices…", "Cihazlar taranıyor…"),
        ["SupportedDevices"] = ("Supported devices (full controls)", "Desteklenen cihazlar (tam kontrol)"),
        ["OtherBluetoothDevices"] = ("Other paired Bluetooth devices", "Diğer eşli Bluetooth cihazları"),
        ["FullControlsBadge"] = ("Full controls", "Tam kontrol"),
        ["BasicBtBadge"] = ("Battery & disconnect", "Pil ve bağlantıyı kes"),
        ["AddButton"] = ("Add", "Ekle"),
        ["AddedBadge"] = ("Added", "Eklendi"),
        ["NoDevicesTitle"] = ("No devices added yet", "Henüz cihaz eklenmedi"),
        ["NoDevicesSubtitle"] = ("Click Add device to connect your Razer mouse, Nothing / CMF audio, Galaxy Buds, Soundcore audio, or any Bluetooth peripheral.",
                                 "Razer farenizi, Nothing / CMF kulaklığınızı, Galaxy Buds'ınızı, Soundcore ses cihazınızı veya herhangi bir Bluetooth cihazınızı eklemek için Cihaz ekle'ye tıklayın."),
        ["NoSupportedFound"] = ("No additional supported USB or Bluetooth devices detected.",
                                "Başka desteklenen USB veya Bluetooth cihazı bulunamadı."),
        ["NoOtherBtFound"] = ("No other paired Bluetooth devices found in Windows.",
                              "Windows'ta başka eşli Bluetooth cihazı bulunamadı."),
        ["DeviceAdded"] = ("Added {0}.", "{0} eklendi."),
        ["DeviceRemoved"] = ("Removed {0}.", "{0} kaldırıldı."),
        ["Customize"] = ("Customize device", "Cihazı özelleştir"),
        ["Rename"] = ("Rename", "Yeniden adlandır"),
        ["RenamePrompt"] = ("Device name", "Cihaz adı"),
        ["ChangeImage"] = ("Change image…", "Görseli değiştir…"),
        ["ResetImage"] = ("Reset to default image", "Varsayılan görsele sıfırla"),
        ["ImageUpdated"] = ("Device image updated.", "Cihaz görseli güncellendi."),
        ["ImageFailed"] = ("Couldn't load that image: {0}", "Görsel yüklenemedi: {0}"),
        ["MoveLeft"] = ("Move earlier", "Öne taşı"),
        ["MoveRight"] = ("Move later", "Arkaya taşı"),
        ["EditHome"] = ("Edit", "Düzenle"),
        ["EditHomeTooltip"] = ("Show, hide and reorder Home cards", "Ana sayfa kartlarını göster, gizle ve sırala"),
        ["DoneEditingHome"] = ("Done", "Bitti"),
        ["ShowOnHome"] = ("Show on Home", "Ana sayfada göster"),
        ["HideFromHome"] = ("Hide from Home", "Ana sayfadan gizle"),
        ["HiddenOnHomeBadge"] = ("Hidden", "Gizli"),
        ["HomeHiddenLabel"] = ("Hidden from Home:", "Ana sayfada gizli:"),
        ["HomeConnectedCount"] = ("{0} of {1} devices connected", "{1} cihazdan {0} tanesi bağlı"),
        ["AudioOutputHint"] = ("Where Windows plays sound", "Windows'un sesi çaldığı aygıt"),
        ["HomeOutputBadge"] = ("Output", "Çıkış"),
        ["HomeProfileActive"] = ("Auto-Profile active: {0}", "Otomatik profil etkin: {0}"),
        ["RemoveDevice"] = ("Remove from DeskHub", "DeskHub'dan kaldır"),
        ["RemoveDeviceConfirm"] = ("Remove \"{0}\" from DeskHub?\n\nYour device stays paired in Windows and can be added again anytime.",
                                   "\"{0}\" DeskHub'dan kaldırılsın mı?\n\nCihazınız Windows'ta eşli kalır ve istediğiniz zaman yeniden ekleyebilirsiniz."),
        ["Cancel"] = ("Cancel", "İptal"),
        ["GenericBluetooth"] = ("Bluetooth device", "Bluetooth cihazı"),
        ["GenericBtHint"] = ("Connect this device in Windows Bluetooth settings to monitor its battery and status.",
                             "Pil ve durumunu izlemek için bu cihazı Windows Bluetooth ayarlarından bağlayın."),
        ["BatteryNotReported"] = ("Windows did not report a battery level for this device.",
                                  "Windows bu cihaz için pil düzeyi bildirmiyor."),
        ["DeviceDetails"] = ("Device info", "Cihaz bilgileri"),
        ["BluetoothAddress"] = ("Bluetooth address", "Bluetooth adresi"),
        ["Driver"] = ("Driver", "Sürücü"),
        ["DriverRazer"] = ("Razer Wireless HID", "Razer Kablosuz HID"),
        ["DriverNothing"] = ("Nothing / CMF NT Link", "Nothing / CMF NT Link"),
        ["DriverSamsung"] = ("Samsung Galaxy Buds SPP", "Samsung Galaxy Buds SPP"),
        ["DriverSoundcore"] = ("Anker Soundcore RFCOMM", "Anker Soundcore RFCOMM"),
        ["DriverGenericBt"] = ("Generic Windows Bluetooth", "Genel Windows Bluetooth"),
        ["NoDevicesTray"] = ("No devices added", "Ekli cihaz yok"),

        // Soundcore headphones & earbuds
        ["SoundcoreModel"] = ("Soundcore model", "Soundcore modeli"),
        ["SoundcoreModelUpdated"] = ("Model switched to {0}.", "Model {0} olarak değiştirildi."),
        ["SoundcoreGeneric"] = ("Generic Soundcore", "Genel Soundcore"),
        ["SoundcoreHint"] = ("Connect your Soundcore headset in Windows Bluetooth to sync battery, ANC, and EQ.",
                             "Pil, ANC ve EQ'yu eşitlemek için Soundcore kulaklığınızı Windows Bluetooth ile bağlayın."),
        ["SoundcoreAncMode"] = ("Noise cancelling mode", "Gürültü engelleme modu"),
        ["SoundcoreTransport"] = ("Transport", "Ulaşım"),
        ["SoundcoreOutdoor"] = ("Outdoor", "Dış mekan"),
        ["SoundcoreIndoor"] = ("Indoor", "İç mekan"),
        ["SoundcoreManual"] = ("Manual", "Manuel"),
        ["SoundcoreLevel"] = ("Level {0}", "Düzey {0}"),
        ["WindNoiseReduction"] = ("Wind noise reduction", "Rüzgar gürültüsü azaltma"),
        ["WindNoiseHint"] = ("Reduces wind buffeting in ANC and transparency modes", "ANC ve şeffaflık modlarında rüzgar sesini azaltır"),
        ["DualConnection"] = ("Dual connection", "Çift bağlantı"),
        ["DualConnectionHint"] = ("Stay connected to two Bluetooth devices at once", "Aynı anda iki Bluetooth cihaza bağlı kalın"),
        ["SoundcoreGamingHint"] = ("Minimizes audio latency for gaming and video", "Oyun ve video için ses gecikmesini en aza indirir"),
        ["SoundcoreTransparencyMode"] = ("Transparency mode", "Şeffaflık modu"),
        ["FullyTransparent"] = ("Fully transparent", "Tam şeffaf"),
        ["VocalMode"] = ("Vocal mode", "Ses modu"),
        ["WearingDetection"] = ("Wearing detection", "Takma algılama"),
        ["WearingDetectionHint"] = ("Auto-pause when removed and resume when worn", "Çıkarıldığında duraklatır, takıldığında devam eder"),
        ["SoundField"] = ("Spatial audio", "Uzamsal ses"),
        ["SoundFieldHint"] = ("Widens soundstage with spatial rendering", "Uzamsal işleme ile ses sahnesini genişletir"),
        ["EasyChat"] = ("Easy chat", "Kolay sohbet"),
        ["EasyChatHint"] = ("Lowers music and enables transparency when you speak", "Konuştuğunuzda müziği kısar ve şeffaflığı açar"),
        ["VoicePickup"] = ("Voice pickup", "Ses yakalama"),
        ["VoicePickupHint"] = ("Enhances voice clarity during calls", "Aramalar sırasında ses netliğini artırır"),
        ["LdacAudio"] = ("LDAC audio", "LDAC ses"),
        ["LdacAudioHint"] = ("High-bitrate Bluetooth audio (may disable dual connection)", "Yüksek bit hızlı Bluetooth ses (çift bağlantıyı kapatabilir)"),
        ["TouchTone"] = ("Touch tone", "Dokunma sesi"),
        ["TouchToneHint"] = ("Play confirmation beep on earbud controls", "Kulaklık kontrollerinde onay sesi çalar"),
        ["LowBatteryPrompt"] = ("Low battery alert", "Düşük pil uyarısı"),
        ["LowBatteryPromptHint"] = ("Play voice prompt when battery is low", "Pil azaldığında sesli uyarı verir"),
        ["InEarTone"] = ("In-ear prompt", "Kulak içi ses"),
        ["InEarToneHint"] = ("Play chime when earbuds are placed in ear", "Kulaklıklar kulağa takıldığında bildirim sesi çalar"),
        ["AutoPowerOff"] = ("Auto power off", "Otomatik kapanma"),
        ["AutoPowerOffHint"] = ("Turn earbuds off automatically when idle", "Boşta kaldığında kulaklıkları otomatik kapatır"),
        ["AutoOffNever"] = ("Off", "Kapalı"),
        ["MinutesShort"] = ("{0} min", "{0} dk"),
        ["VolumeLimit"] = ("Safe volume limit", "Yüksek ses sınırı"),
        ["VolumeLimitHint"] = ("Cap maximum playback volume to protect hearing", "İşitmeyi korumak için en yüksek ses düzeyini sınırlar"),
        ["FindSoundcore"] = ("Find earbuds", "Kulaklıkları bul"),
        ["FindSoundcoreHint"] = ("Play a loud chime on both earbuds to locate them", "Yerlerini bulmak için her iki kulaklıkta yüksek ses çalar"),
        ["CustomEq8Band"] = ("8-band custom EQ", "8 bantlı özel EQ"),
        ["ResetFlat"] = ("Reset flat", "Düzleştir"),
        ["Firmware"] = ("Firmware", "Yazılım"),

        // v0.6.0 — Tray flyout upgrades, Audio output switcher & Smart tray pin
        ["LeftClickFlyout"] = ("Left-click tray opens Quick Flyout", "Tepsiye sol tıklama Hızlı Pencereyi açar"),
        ["LeftClickFlyoutHint"] = ("Double-click (or use the flyout button) to open the full window",
                                   "Tam pencereyi açmak için çift tıklayın (veya penceredeki düğmeyi kullanın)"),
        ["Connect"] = ("Connect", "Bağlan"),
        ["Connecting"] = ("Connecting…", "Bağlanıyor…"),
        ["UpdateAvailableBadge"] = ("Update {0}", "Güncelle {0}"),
        ["AudioOutput"] = ("Audio output", "Ses çıkışı"),
        ["ActiveOutput"] = ("Active output", "Aktif çıkış"),
        ["SetAsOutput"] = ("Set output", "Çıkış yap"),
        ["TrayPinLowest"] = ("Auto (lowest battery)", "Otomatik (en düşük pil)"),

        // v0.6.0 — Custom Global Hotkeys
        ["GlobalHotkeys"] = ("Global hotkeys", "Genel kısayollar"),
        ["HotkeyCycleAnc"] = ("Cycle ANC mode", "ANC modunu değiştir"),
        ["HotkeyCycleAncHint"] = ("Cycles ANC / Transparency / Off on your connected headset",
                                  "Bağlı kulaklıkta ANC / Şeffaflık / Kapalı arasında geçiş yapar"),
        ["HotkeyGamingMode"] = ("Toggle Gaming / Low-latency", "Oyun / Düşük gecikme aç/kapat"),
        ["HotkeyGamingModeHint"] = ("Switches low-latency or gaming mode on your active headset",
                                    "Aktif kulaklıkta düşük gecikme veya oyun modunu açıp kapatır"),
        ["HotkeyOpenFlyout"] = ("Open Quick Flyout", "Hızlı Pencereyi aç"),
        ["HotkeyOpenFlyoutHint"] = ("Opens or hides the DeskHub tray flyout from anywhere",
                                    "DeskHub hızlı penceresini her yerden açar veya gizler"),
        ["HotkeyUnbound"] = ("Not set", "Atanmadı"),
        ["HotkeyRecording"] = ("Press keys…", "Tuşlara basın…"),
        ["HotkeyClear"] = ("Clear", "Temizle"),
        ["HotkeyConflict"] = ("Shortcut is already used by another app.", "Bu kısayol başka bir uygulama tarafından kullanılıyor."),
        ["GamingModeOnToast"] = ("{0} · Low latency On", "{0} · Düşük gecikme Açık"),
        ["GamingModeOffToast"] = ("{0} · Low latency Off", "{0} · Düşük gecikme Kapalı"),

        // v0.6.0 — Game / App Auto-Profiles
        ["NavProfiles"] = ("Profiles", "Profiller"),
        ["ProfilesTitle"] = ("Auto-Profiles", "Otomatik Profiller"),
        ["ProfilesSubtitle"] = ("Automatically switch mouse DPI, polling rate, headset modes, and audio output when apps or games run.",
                                "Uygulama veya oyunlar çalıştığında fare DPI, polling hızı, kulaklık modları ve ses çıkışını otomatik değiştirin."),
        ["ProfilesEnabled"] = ("Enable Auto-Profiles", "Otomatik Profilleri etkinleştir"),
        ["ProfilesEnabledHint"] = ("Restores your previous device settings automatically when the app closes",
                                   "Uygulama kapandığında önceki cihaz ayarlarınızı otomatik geri yükler"),
        ["NewProfile"] = ("New profile", "Yeni profil"),
        ["EditProfile"] = ("Edit profile", "Profili düzenle"),
        ["Duplicate"] = ("Duplicate", "Çoğalt"),
        ["Delete"] = ("Delete", "Sil"),
        ["NoProfilesYet"] = ("No Auto-Profiles yet. Click \"New profile\" to set up automatic settings for a game or app.",
                             "Henüz otomatik profil yok. Bir oyun veya uygulama için otomatik ayar oluşturmak üzere \"Yeni profil\"e tıklayın."),
        ["ProfileName"] = ("Profile name", "Profil adı"),
        ["TargetProcess"] = ("Target app / game (.exe)", "Hedef uygulama / oyun (.exe)"),
        ["PickRunningApp"] = ("Pick running app…", "Çalışan uygulama seç…"),
        ["BrowseExe"] = ("Browse…", "Gözat…"),
        ["TriggerMode"] = ("Activation trigger", "Tetikleyici"),
        ["TriggerWhileRunning"] = ("While running", "Çalışırken"),
        ["TriggerWhileFocused"] = ("While focused", "Odaktayken"),
        ["TriggerWhileRunningHint"] = ("Stays active when Alt-Tabbing; reverts when the app exits",
                                       "Alt-Tab yaparken aktif kalır; uygulama kapanınca geri döner"),
        ["TriggerWhileFocusedHint"] = ("Switches immediately on Alt-Tab focus in/out",
                                       "Alt-Tab ile odak değiştiğinde anında geçiş yapar"),
        ["ProfileUnchanged"] = ("Leave unchanged", "Değiştirme"),
        ["ProfileMouseDpi"] = ("Mouse DPI", "Fare DPI"),
        ["ProfileMousePolling"] = ("Mouse polling rate", "Fare polling hızı"),
        ["ProfileGamingMode"] = ("Headset Gaming / Low-latency", "Kulaklık Oyun / Düşük gecikme"),
        ["ProfileNoiseControl"] = ("Headset Noise Control", "Kulaklık Gürültü Kontrolü"),
        ["ProfileAudioOutput"] = ("Windows audio output", "Windows ses çıkışı"),
        ["ProfileActiveBadge"] = ("Active", "Aktif"),
        ["RevertProfile"] = ("Revert", "Geri al"),
        ["ProfileActivatedToast"] = ("Profile active · {0}", "Profil aktif · {0}"),
        ["ProfileEndedToast"] = ("Profile ended · {0}", "Profil bitti · {0}"),
        ["ProfileSaved"] = ("Profile saved.", "Profil kaydedildi."),
        ["ProfileNameRequired"] = ("Enter a profile name and target .exe.", "Profil adı ve hedef .exe girin."),

        // v0.6.0 — Logitech HID++ 2.0 mice
        ["DriverLogitech"] = ("Logitech HID++ 2.0", "Logitech HID++ 2.0"),
        ["MouseAsleep"] = ("Asleep", "Uykuda"),
        ["LogitechHint"] = ("Move or click your Logitech mouse to wake it if it is asleep.",
                            "Logitech fareniz uykudaysa uyandırmak için hareket ettirin veya tıklayın."),
        ["LogitechDpiStagesHint"] = ("Click a stage to switch immediately, or edit the stages shown in the tray flyout.",
                                     "Anında geçmek için bir aşamaya tıklayın veya tepsi penceresindeki aşamaları düzenleyin."),
        ["LogitechOnboardNote"] = ("Onboard Memory Mode is enabled on this mouse; some DPI changes may be temporary.",
                                   "Bu farede Dahili Bellek Modu açık; bazı DPI değişiklikleri geçici olabilir."),
        ["LogitechSlot"] = ("Receiver slot {0}", "Alıcı yuvası {0}"),
        ["LogitechWired"] = ("Direct USB", "Doğrudan USB"),
        ["SaveStages"] = ("Save stages", "Aşamaları kaydet"),
    };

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

        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Every string in the current language, for the XAML resource dictionary.</summary>
    public static IEnumerable<(string Key, string Text)> All =>
        Strings.Select(s => (s.Key, IsTurkish ? s.Value.Tr : s.Value.En));

    public static string T(string key) =>
        Strings.TryGetValue(key, out var value) ? (IsTurkish ? value.Tr : value.En) : key;

    public static string F(string key, params object[] args) =>
        string.Format(IsTurkish ? new CultureInfo("tr-TR") : CultureInfo.InvariantCulture, T(key), args);

    public static string Percent(int value) => F("Percent", value);

    /// <summary>"800", or "800 × 1600" when the X and Y sensitivities differ.</summary>
    public static string Dpi(DpiStage stage) =>
        stage.IsSymmetric
            ? stage.X.ToString(CultureInfo.CurrentCulture)
            : $"{stage.X.ToString(CultureInfo.CurrentCulture)} × {stage.Y.ToString(CultureInfo.CurrentCulture)}";

    public static string Minutes(int minutes) => minutes == 1 ? T("OneMinute") : F("Minutes", minutes);

    public static string NothingAncName(NothingAncMode mode) => mode switch
    {
        NothingAncMode.Off => T("AncOff"),
        NothingAncMode.Transparency => T("AncTransparency"),
        NothingAncMode.High => T("AncHigh"),
        NothingAncMode.Mid => T("AncMid"),
        NothingAncMode.Low => T("AncLow"),
        NothingAncMode.Adaptive => T("AncAdaptive"),
        _ => T("AncOff"),
    };

    public static string NothingEqName(NothingEqPreset preset) => preset switch
    {
        NothingEqPreset.DiracOpteo => T("EqDirac"),
        NothingEqPreset.Rock => T("EqRock"),
        NothingEqPreset.Electronic => T("EqElectronic"),
        NothingEqPreset.Pop => T("EqPop"),
        NothingEqPreset.Vocals => T("EqVocals"),
        NothingEqPreset.Classical => T("EqClassical"),
        NothingEqPreset.Custom => T("EqCustom"),
        _ => T("EqPop"),
    };

    public static string NothingSpatialName(NothingSpatialMode mode) => mode switch
    {
        NothingSpatialMode.Concert => T("SpatialConcert"),
        NothingSpatialMode.Cinema => T("SpatialCinema"),
        _ => T("Off"),
    };

    public static string BudsNoiseName(BudsNoiseMode mode) => mode switch
    {
        BudsNoiseMode.Anc => T("AncOn"),
        BudsNoiseMode.Ambient => T("AncAmbient"),
        _ => T("AncOff"),
    };

    public static string BudsEqName(BudsEqPreset preset) => preset switch
    {
        BudsEqPreset.BassBoost => T("EqBassBoost"),
        BudsEqPreset.Soft => T("EqSoft"),
        BudsEqPreset.Dynamic => T("EqDynamic"),
        BudsEqPreset.Clear => T("EqClear"),
        BudsEqPreset.TrebleBoost => T("EqTrebleBoost"),
        _ => T("EqNormal"),
    };

    public static string BudsPlacementName(BudsPlacement placement) => placement switch
    {
        BudsPlacement.Wearing => T("Wearing"),
        BudsPlacement.Idle => T("Idle"),
        BudsPlacement.InOpenCase or BudsPlacement.InClosedCase => T("InCase"),
        BudsPlacement.Charging => T("Charging"),
        _ => T("Disconnected"),
    };

    public static string SoundcoreAmbientName(SoundcoreAmbientMode mode) => mode switch
    {
        SoundcoreAmbientMode.NoiseCanceling => T("AncOn"),
        SoundcoreAmbientMode.Transparency => T("AncTransparency"),
        _ => T("AncOff"),
    };

    /// <summary>A plain-language explanation for a mouse error, in the current language.</summary>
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
