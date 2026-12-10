using System.Collections.Generic;
using System.ComponentModel;
using DLLauncher.Models;

namespace DLLauncher.Services;

/// <summary>
/// Dynamic RU / EN localization hub supporting both strongly-typed compiled bindings and indexer lookup.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    public static LocalizationService Instance { get; } = new();

    private AppLanguage _language = AppLanguage.Ru;
    public event PropertyChangedEventHandler? PropertyChanged;

    public AppLanguage CurrentLanguage => _language;

    public void SetLanguage(AppLanguage language)
    {
        if (_language == language) return;
        _language = language;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public string this[string key] => Get(key);

    private string Get(string key)
    {
        var dict = _language == AppLanguage.Ru ? RuStrings : EnStrings;
        if (dict.TryGetValue(key, out var val)) return val;
        return EnStrings.TryGetValue(key, out var fallback) ? fallback : key;
    }

    // Strongly-typed compiled binding properties
    public string NavPlay => Get("NavPlay");
    public string NavMods => Get("NavMods");
    public string NavSkins => Get("NavSkins");
    public string NavAccounts => Get("NavAccounts");
    public string NavLogs => Get("NavLogs");
    public string NavServer => Get("NavServer");
    public string NavSettings => Get("NavSettings");
    public string PlayButton => Get("PlayButton");
    public string LaunchingButton => Get("LaunchingButton");
    public string StopGameButton => Get("StopGameButton");
    public string AccountSwitch => Get("AccountSwitch");
    public string AccountSignOut => Get("AccountSignOut");
    public string Notifications => Get("Notifications");
    public string NoNotifications => Get("NoNotifications");
    public string ClearAll => Get("ClearAll");
    public string SelectedVersion => Get("SelectedVersion");
    public string LoaderLabel => Get("LoaderLabel");
    public string SecondaryLoaderLabel => Get("SecondaryLoaderLabel");
    public string ProfileLabel => Get("ProfileLabel");
    public string NewProfile => Get("NewProfile");
    public string RamAllocation => Get("RamAllocation");
    public string JavaRuntime => Get("JavaRuntime");
    public string SearchVersions => Get("SearchVersions");
    public string AllVersions => Get("AllVersions");
    public string ReleasesOnly => Get("ReleasesOnly");
    public string Snapshots => Get("Snapshots");
    public string LegacyVersions => Get("LegacyVersions");
    public string RefreshList => Get("RefreshList");
    public string StatusReady => Get("StatusReady");
    public string ModsTitle => Get("ModsTitle");
    public string ModsSubtitle => Get("ModsSubtitle");
    public string ModsDropHint => Get("ModsDropHint");
    public string ModsInstalledTab => Get("ModsInstalledTab");
    public string ModsBrowseTab => Get("ModsBrowseTab");
    public string SearchMods => Get("SearchMods");
    public string InstallMod => Get("InstallMod");
    public string OpenModsFolder => Get("OpenModsFolder");
    public string CompatibilityWarnings => Get("CompatibilityWarnings");
    public string ServerTitle => Get("ServerTitle");
    public string ServerSubtitle => Get("ServerSubtitle");
    public string CreateServer => Get("CreateServer");
    public string StartServer => Get("StartServer");
    public string StopServer => Get("StopServer");
    public string RestartServer => Get("RestartServer");
    public string ServerConsole => Get("ServerConsole");
    public string SendCommand => Get("SendCommand");
    public string SettingsTitle => Get("SettingsTitle");
    public string SettingsGame => Get("SettingsGame");
    public string SettingsGameSub => Get("SettingsGameSub");
    public string SettingsAppearance => Get("SettingsAppearance");
    public string SettingsAppearanceSub => Get("SettingsAppearanceSub");
    public string SettingsDownloads => Get("SettingsDownloads");
    public string SettingsDownloadsSub => Get("SettingsDownloadsSub");
    public string SettingsAccounts => Get("SettingsAccounts");
    public string SettingsAccountsSub => Get("SettingsAccountsSub");
    public string SettingsLauncher => Get("SettingsLauncher");
    public string SettingsLauncherSub => Get("SettingsLauncherSub");
    public string SettingsAbout => Get("SettingsAbout");
    public string SettingsAboutSub => Get("SettingsAboutSub");
    public string ClearCache => Get("ClearCache");
    public string ResetDefaults => Get("ResetDefaults");
    public string OpenLogsFolder => Get("OpenLogsFolder");
    public string AddAccount => Get("AddAccount");
    public string MakePrimary => Get("MakePrimary");
    public string Delete => Get("Delete");
    public string Save => Get("Save");
    public string Browse => Get("Browse");
    public string AutoDetect => Get("AutoDetect");
    public string ThemeSpace => Get("ThemeSpace");
    public string ThemeWinter => Get("ThemeWinter");
    public string ThemeAutumn => Get("ThemeAutumn");
    public string ThemeSpring => Get("ThemeSpring");
    public string ThemeSummer => Get("ThemeSummer");

    private static readonly Dictionary<string, string> RuStrings = new()
    {
        ["NavPlay"] = "Главная",
        ["NavMods"] = "Контент и сборки",
        ["NavSkins"] = "Гардероб скинов",
        ["NavAccounts"] = "Аккаунты",
        ["NavLogs"] = "Консоль и журнал",
        ["NavServer"] = "Сервер",
        ["NavSettings"] = "Настройки",
        ["PlayButton"] = "ИГРАТЬ",
        ["LaunchingButton"] = "ЗАПУСК...",
        ["StopGameButton"] = "ОСТАНОВИТЬ",
        ["AccountSwitch"] = "Сменить аккаунт",
        ["AccountSignOut"] = "Выйти из профиля",
        ["Notifications"] = "Уведомления",
        ["NoNotifications"] = "Новых уведомлений нет",
        ["ClearAll"] = "Очистить",
        ["SelectedVersion"] = "Выбранная версия",
        ["LoaderLabel"] = "Загрузчик",
        ["SecondaryLoaderLabel"] = "Доп. загрузчик",
        ["ProfileLabel"] = "Профиль",
        ["NewProfile"] = "Новый профиль",
        ["RamAllocation"] = "Выделение RAM",
        ["JavaRuntime"] = "Среда Java",
        ["SearchVersions"] = "Поиск версии Minecraft...",
        ["AllVersions"] = "Все",
        ["ReleasesOnly"] = "Релизы",
        ["Snapshots"] = "Снапшоты",
        ["LegacyVersions"] = "Альфа / Бета",
        ["RefreshList"] = "Обновить",
        ["StatusReady"] = "Готов к полёту",
        ["ModsTitle"] = "Управление модами",
        ["ModsSubtitle"] = "Устанавливайте, включайте и проверяйте совместимость модов выбранного профиля",
        ["ModsDropHint"] = "Перетащите .jar файлы сюда или выберите из поиска Modrinth / CurseForge",
        ["ModsInstalledTab"] = "Установленные",
        ["ModsBrowseTab"] = "Поиск модов",
        ["SearchMods"] = "Найти моды (Sodium, JEI, Create...)",
        ["InstallMod"] = "Установить",
        ["OpenModsFolder"] = "Папка mods",
        ["CompatibilityWarnings"] = "Предупреждения совместимости",
        ["ServerTitle"] = "Локальный сервер",
        ["ServerSubtitle"] = "Создайте и запустите собственный Minecraft-сервер с живой консолью",
        ["CreateServer"] = "Создать сервер",
        ["StartServer"] = "Запустить",
        ["StopServer"] = "Остановить",
        ["RestartServer"] = "Рестарт",
        ["ServerConsole"] = "Консоль сервера",
        ["SendCommand"] = "Отправить",
        ["SettingsTitle"] = "Настройки",
        ["SettingsGame"] = "Игра",
        ["SettingsGameSub"] = "Оперативная память, путь Java, аргументы JVM и параметры окна",
        ["SettingsAppearance"] = "Внешний вид",
        ["SettingsAppearanceSub"] = "Сезонные темы, плотность интерфейса, язык, анимации и эффект стекла",
        ["SettingsDownloads"] = "Загрузки",
        ["SettingsDownloadsSub"] = "Многопоточность, выбор зеркала загрузки и управление кэшем",
        ["SettingsAccounts"] = "Аккаунты",
        ["SettingsAccountsSub"] = "Офлайн, Microsoft (OAuth + XBL/XSTS), Ely.by и Authlib-серверы",
        ["SettingsLauncher"] = "Лаунчер",
        ["SettingsLauncherSub"] = "Автозапуск, обновления, папка логов и сброс конфигурации",
        ["SettingsAbout"] = "О программе",
        ["SettingsAboutSub"] = "DL Launcher — космический Minecraft-лаунчер от dimaladno",
        ["ClearCache"] = "Очистить кэш",
        ["ResetDefaults"] = "Сбросить до дефолта",
        ["OpenLogsFolder"] = "Открыть папку логов",
        ["AddAccount"] = "Добавить аккаунт",
        ["MakePrimary"] = "Сделать основным",
        ["Delete"] = "Удалить",
        ["Save"] = "Сохранить",
        ["Browse"] = "Обзор...",
        ["AutoDetect"] = "Автопоиск",
        ["ThemeSpace"] = "Космос",
        ["ThemeWinter"] = "Зима",
        ["ThemeAutumn"] = "Осень",
        ["ThemeSpring"] = "Весна",
        ["ThemeSummer"] = "Лето"
    };

    private static readonly Dictionary<string, string> EnStrings = new()
    {
        ["NavPlay"] = "Home",
        ["NavMods"] = "Content & Packs",
        ["NavSkins"] = "Skin Wardrobe",
        ["NavAccounts"] = "Accounts",
        ["NavLogs"] = "Console & Logs",
        ["NavServer"] = "Server",
        ["NavSettings"] = "Settings",
        ["PlayButton"] = "PLAY",
        ["LaunchingButton"] = "LAUNCHING...",
        ["StopGameButton"] = "STOP GAME",
        ["AccountSwitch"] = "Switch Account",
        ["AccountSignOut"] = "Sign Out",
        ["Notifications"] = "Notifications",
        ["NoNotifications"] = "No new notifications",
        ["ClearAll"] = "Clear",
        ["SelectedVersion"] = "Selected Version",
        ["LoaderLabel"] = "Loader",
        ["SecondaryLoaderLabel"] = "Add-on Loader",
        ["ProfileLabel"] = "Profile",
        ["NewProfile"] = "New Profile",
        ["RamAllocation"] = "RAM Allocation",
        ["JavaRuntime"] = "Java Runtime",
        ["SearchVersions"] = "Search Minecraft version...",
        ["AllVersions"] = "All",
        ["ReleasesOnly"] = "Releases",
        ["Snapshots"] = "Snapshots",
        ["LegacyVersions"] = "Alpha / Beta",
        ["RefreshList"] = "Refresh",
        ["StatusReady"] = "Ready for launch",
        ["ModsTitle"] = "Mod Manager",
        ["ModsSubtitle"] = "Install, toggle, and verify loader compatibility for the active profile",
        ["ModsDropHint"] = "Drag & drop .jar files here or browse Modrinth / CurseForge",
        ["ModsInstalledTab"] = "Installed",
        ["ModsBrowseTab"] = "Browse Mods",
        ["SearchMods"] = "Search mods (Sodium, JEI, Create...)",
        ["InstallMod"] = "Install",
        ["OpenModsFolder"] = "Open mods folder",
        ["CompatibilityWarnings"] = "Compatibility Warnings",
        ["ServerTitle"] = "Local Server",
        ["ServerSubtitle"] = "Create and manage your own Minecraft server with live console output",
        ["CreateServer"] = "Create Server",
        ["StartServer"] = "Start",
        ["StopServer"] = "Stop",
        ["RestartServer"] = "Restart",
        ["ServerConsole"] = "Server Console",
        ["SendCommand"] = "Send",
        ["SettingsTitle"] = "Settings",
        ["SettingsGame"] = "Game",
        ["SettingsGameSub"] = "Memory limits, Java executable, JVM flags, and display resolution",
        ["SettingsAppearance"] = "Appearance",
        ["SettingsAppearanceSub"] = "Seasonal themes, UI density, language, animations, and frosted glass",
        ["SettingsDownloads"] = "Downloads",
        ["SettingsDownloadsSub"] = "Concurrency threads, download mirror selection, and cache storage",
        ["SettingsAccounts"] = "Accounts",
        ["SettingsAccountsSub"] = "Offline, Microsoft (OAuth + XBL/XSTS), Ely.by, and custom Authlib servers",
        ["SettingsLauncher"] = "Launcher",
        ["SettingsLauncherSub"] = "Startup behavior, update checks, logs folder, and configuration reset",
        ["SettingsAbout"] = "About",
        ["SettingsAboutSub"] = "DL Launcher — cosmic Minecraft launcher crafted by dimaladno",
        ["ClearCache"] = "Clear Cache",
        ["ResetDefaults"] = "Reset to Defaults",
        ["OpenLogsFolder"] = "Open Logs Folder",
        ["AddAccount"] = "Add Account",
        ["MakePrimary"] = "Set Primary",
        ["Delete"] = "Delete",
        ["Save"] = "Save",
        ["Browse"] = "Browse...",
        ["AutoDetect"] = "Auto-detect",
        ["ThemeSpace"] = "Space",
        ["ThemeWinter"] = "Winter",
        ["ThemeAutumn"] = "Autumn",
        ["ThemeSpring"] = "Spring",
        ["ThemeSummer"] = "Summer"
    };
}
