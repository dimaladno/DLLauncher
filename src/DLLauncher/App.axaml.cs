using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using DLLauncher.Services;
using DLLauncher.Services.Auth;
using DLLauncher.Services.Interfaces;
using DLLauncher.Services.Loaders;
using DLLauncher.Services.Security;
using DLLauncher.ViewModels;
using DLLauncher.Views;

namespace DLLauncher;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _ = BootstrapFastStartupAsync(desktop, this);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task BootstrapFastStartupAsync(IClassicDesktopStyleApplicationLifetime desktop, Application app)
    {
        var sw = Stopwatch.StartNew();
        var settingsService = new SettingsService();
        var logger = new LauncherLogger(settingsService.LogsDirectory);
        logger.Info("Startup", "Инициализация DL Launcher...");

        SplashWindow? splash = null;
        try
        {
            var splashVm = new SplashViewModel();
            splash = new SplashWindow { DataContext = splashVm };
            desktop.MainWindow = splash;
            splash.Show();
            var themeService = new ThemeService();
            var downloadService = new DownloadService(settingsService);
            var javaService = new JavaService(settingsService, downloadService);
            var versionService = new VersionService(downloadService, settingsService);

            ILoaderProvider[] providers =
            [
                new VanillaProvider(versionService, downloadService),
                new OptiFineProvider(downloadService),
                new FabricProvider(downloadService, versionService),
                new ForgeProvider(downloadService, versionService),
                new NeoForgeProvider(downloadService, versionService),
                new QuiltProvider(downloadService, versionService),
                new LiteLoaderProvider(downloadService)
            ];

            var loaderService = new LoaderService(providers);
            var tokenStore = new SecureTokenStore(settingsService);

            void AuthLog(string line) => logger.Info("Auth", line);

            var msProvider = new MicrosoftAuthProvider(AuthLog);
            var elyProvider = new ElyByAuthProvider(AuthLog);
            var customProvider = new CustomAuthlibAuthProvider(AuthLog);
            IAuthProvider[] authProviders =
            [
                new OfflineAuthProvider(),
                msProvider,
                elyProvider,
                customProvider
            ];

            var authService = new AuthService(settingsService, tokenStore, authProviders, logger);
            var embeddedSkinServer = new EmbeddedSkinServerService(settingsService);
            var skinService = new SkinService(settingsService, downloadService, authService, embeddedSkinServer);
            var dialogService = new DialogService(authService, skinService);

            var gameLaunchService = new GameLaunchService(settingsService, versionService, loaderService, javaService, authService, skinService, logger);
            var modService = new ModService(settingsService, downloadService);
            var modpackService = new ModpackService(settingsService);
            var updateService = new UpdateService();

            desktop.Exit += (_, _) =>
            {
                logger.Info("Startup", "Завершение работы DL Launcher...");
                updateService.Dispose();
                embeddedSkinServer.Dispose();
                skinService.Dispose();
                downloadService.Dispose();
                msProvider.Dispose();
                elyProvider.Dispose();
                customProvider.Dispose();
            };

            splashVm.Progress = 35;
            splashVm.StatusMessage = "Загрузка конфигурации...";

            await settingsService.LoadAsync();
            var cfg = settingsService.Config;

            LocalizationService.Instance.SetLanguage(cfg.Appearance.Language);
            themeService.ApplyTheme(
                cfg.Appearance.Theme,
                cfg.Appearance.CardOpacity,
                cfg.Appearance.BlurEnabled,
                cfg.Appearance.Density);
            themeService.ApplyFontPreset(cfg.Appearance.FontPreset);

            splashVm.Progress = 75;
            splashVm.StatusMessage = "Подготовка интерфейса...";

            MainWindowViewModel? mainVm = null;
            void Notify(string title, string msg, Models.WarningSeverity sev)
            {
                logger.Write(
                    sev == Models.WarningSeverity.Error ? LogLevel.Error
                    : sev == Models.WarningSeverity.Warning ? LogLevel.Warn
                    : LogLevel.Info,
                    "UI",
                    $"{title}: {msg}");
                mainVm?.PushNotification(title, msg, sev);
            }

            var accountStore = new AccountStateStore(settingsService, authService, skinService, Notify);

            var playVm = new PlayViewModel(
                settingsService, versionService, loaderService, javaService, gameLaunchService,
                skinService, dialogService, accountStore, Notify,
                () => _ = mainVm?.NavigateCommand.ExecuteAsync("Accounts"),
                themeName => _ = mainVm?.QuickSelectThemeCommand.ExecuteAsync(themeName),
                () => _ = mainVm?.NavigateCommand.ExecuteAsync("Logs"));

            mainVm = new MainWindowViewModel(
                settingsService,
                themeService,
                downloadService,
                dialogService,
                accountStore,
                playVm,
                () => new AccountsViewModel(accountStore, dialogService, Notify, () => _ = mainVm?.NavigateCommand.ExecuteAsync("Skins")),
                () => new ModsViewModel(settingsService, modService, modpackService, Notify),
                () => new SkinsViewModel(settingsService, skinService, accountStore, Notify),
                () => new ServerViewModel(settingsService, new ServerService(settingsService, loaderService, javaService), versionService, Notify),
                () => new LogsViewModel(logger, settingsService),
                () => new SettingsViewModel(settingsService, themeService, downloadService, javaService, authService, skinService, dialogService, accountStore, updateService, Notify));

            splashVm.Progress = 100;
            splashVm.StatusMessage = "Готово!";
            await Task.Delay(140);

            var mainWindow = new MainWindow(themeService, settingsService)
            {
                DataContext = mainVm
            };
            dialogService.AttachOwner(mainWindow);

            TrayIcon? trayIcon = null;
            try
            {
                using var iconStream = AssetLoader.Open(new Uri("avares://DLLauncher/Assets/dl-logo.ico"));
                var openItem = new NativeMenuItem("Открыть DL Launcher");
                openItem.Click += (_, _) => mainWindow.RestoreFromTray();

                var playItem = new NativeMenuItem("Запустить Minecraft");
                playItem.Click += (_, _) =>
                {
                    if (!mainVm.PlayVm.IsLaunching && !mainVm.PlayVm.IsGameRunning)
                        _ = mainVm.PlayVm.PlayOrStopCommand.ExecuteAsync(null);
                };

                var exitItem = new NativeMenuItem("Выход");
                exitItem.Click += (_, _) => desktop.Shutdown();

                var menu = new NativeMenu();
                menu.Items.Add(openItem);
                menu.Items.Add(playItem);
                menu.Items.Add(new NativeMenuItemSeparator());
                menu.Items.Add(exitItem);

                trayIcon = new TrayIcon
                {
                    Icon = new WindowIcon(iconStream),
                    ToolTipText = "DL Launcher",
                    Menu = menu,
                    IsVisible = true
                };
                trayIcon.Clicked += (_, _) =>
                {
                    if (mainWindow.IsVisible && mainWindow.WindowState != WindowState.Minimized)
                    {
                        mainWindow.WindowState = WindowState.Minimized;
                    }
                    else
                    {
                        mainWindow.RestoreFromTray();
                    }
                };
                TrayIcon.SetIcons(app, [trayIcon]);
            }
            catch (Exception ex)
            {
                logger.Warn("Tray", $"Иконка системного трея не инициализирована: {ex.Message}");
            }

            desktop.Exit += (_, _) =>
            {
                if (trayIcon is not null)
                {
                    try
                    {
                        trayIcon.IsVisible = false;
                        trayIcon.Dispose();
                    }
                    catch { /* ignore */ }
                }
            };

            desktop.MainWindow = mainWindow;
            mainWindow.Show();
            splash.Close();

            logger.Info("Startup", $"Окно открыто за {sw.ElapsedMilliseconds} мс (Lazy Load активен).");

            // Defer heavy network/disk/skin-server startup until AFTER MainWindow renders cleanly
            _ = Task.Run(() =>
            {
                embeddedSkinServer.Start();
                logger.Info("SkinEngine", embeddedSkinServer.IsRunning
                    ? $"Встроенный скин-сервер активен на {embeddedSkinServer.BaseUrl}"
                    : "Встроенный скин-сервер не запущен (порт недоступен).");
            });
            _ = mainVm.InitializeHomeAsync();

            if (cfg.Launcher.AutoCheckUpdates)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(3200);
                    var res = await updateService.CheckForUpdatesAsync();
                    if (res.IsUpdateAvailable)
                    {
                        Notify(
                            "Доступно обновление DL Launcher",
                            $"Вышла версия v{res.LatestVersion} (у вас v{res.CurrentVersion}). Откройте Настройки → Проверить обновления.",
                            Models.WarningSeverity.Info);
                    }
                });
            }
        }
        catch (Exception ex)
        {
            logger.Error("Startup", $"Критическая ошибка запуска: {ex}");
            var crashWindow = new CrashReportWindow(ex.ToString(), settingsService.LogsDirectory);
            desktop.MainWindow = crashWindow;
            crashWindow.Show();
            try { splash?.Close(); } catch { /* ignore */ }
        }
    }
}
