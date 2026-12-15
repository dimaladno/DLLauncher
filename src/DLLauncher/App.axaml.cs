using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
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
        var securityAudit = new SecurityAuditService(settingsService.LogsDirectory);
        securityAudit.Record("LAUNCHER_START", Models.WarningSeverity.Info, $"DL Launcher v{UpdateService.CurrentVersionString} initialized.");
        logger.Info("Startup", $"Инициализация DL Launcher v{UpdateService.CurrentVersionString}...");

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
            var tokenStore = settingsService.TokenStore;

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
            var updateService = new UpdateService(settingsService, tokenStore);

            desktop.Exit += (_, _) =>
            {
                logger.Info("Startup", "Завершение работы DL Launcher...");
                gameLaunchService.Dispose();
                updateService.Dispose();
                embeddedSkinServer.Dispose();
                skinService.Dispose();
                downloadService.Dispose();
                msProvider.Dispose();
                elyProvider.Dispose();
                customProvider.Dispose();
            };

            splashVm.Progress = 35;
            splashVm.StatusMessage = "Загрузка конфигурации и тем...";

            await settingsService.LoadAsync();
            var cfg = settingsService.Config;

            // Scan player custom themes in data/themes/ safely
            themeService.ReloadCustomThemes(settingsService.ThemesDirectory);

            LocalizationService.Instance.SetLanguage(cfg.Appearance.Language);
            themeService.ApplyThemeById(
                cfg.Appearance.CustomThemeId,
                cfg.Appearance.Theme,
                cfg.Appearance.CardOpacity,
                cfg.Appearance.BlurEnabled,
                cfg.Appearance.Density,
                out var themeFallbackWarning);

            if (string.IsNullOrWhiteSpace(cfg.Appearance.CustomThemeId))
                themeService.ApplyFontPreset(cfg.Appearance.FontPreset);

            splashVm.Progress = 75;
            splashVm.StatusMessage = "Подготовка интерфейса...";

            MainWindowViewModel? mainVm = null;
            MainWindow? mainWindow = null;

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

            void ShowOnboardingWizard()
            {
                Dispatcher.UIThread.Post(() =>
                {
                    var obVm = new OnboardingViewModel(settingsService, themeService);
                    var obWin = new OnboardingWindow(themeService, obVm);
                    if (mainWindow is { IsVisible: true })
                        _ = obWin.ShowDialog(mainWindow);
                    else
                        obWin.Show();
                });
            }

            var accountStore = new AccountStateStore(settingsService, authService, skinService, Notify);

            var playVm = new PlayViewModel(
                settingsService, versionService, loaderService, javaService, gameLaunchService,
                skinService, dialogService, accountStore, Notify,
                () => _ = mainVm?.NavigateCommand.ExecuteAsync("Accounts"),
                themeName => _ = mainVm?.QuickSelectThemeCommand.ExecuteAsync(themeName),
                () => _ = mainVm?.NavigateCommand.ExecuteAsync("Logs"),
                () => _ = mainVm?.NavigateCommand.ExecuteAsync("Mods"),
                () => _ = mainVm?.NavigateCommand.ExecuteAsync("Skins"),
                modService,
                preset => _ = mainVm?.OpenModpackInHubAsync(preset));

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
                () => new SettingsViewModel(settingsService, themeService, downloadService, javaService, authService, skinService, dialogService, accountStore, updateService, Notify, ShowOnboardingWizard, res => mainVm?.PresentAvailableUpdate(res, forceOpenModal: true), () => mainVm?.PendingUpdate),
                ShowOnboardingWizard,
                updateService,
                () => desktop.Shutdown());

            splashVm.Progress = 100;
            splashVm.StatusMessage = "Готово!";
            await Task.Delay(120);

            mainWindow = new MainWindow(themeService, settingsService)
            {
                DataContext = mainVm
            };
            dialogService.AttachOwner(mainWindow);

            // Honor CloseLauncherOnGameStart cleanly (hide while game runs, restore on exit)
            gameLaunchService.GameStarted += (_, _) =>
            {
                if (settingsService.Config.Launcher.CloseLauncherOnGameStart)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        PerformanceGovernor.SetSuspended(true);
                        mainWindow.Hide();
                    });
                }
            };
            gameLaunchService.GameExited += (_, _) =>
            {
                if (settingsService.Config.Launcher.CloseLauncherOnGameStart)
                {
                    Dispatcher.UIThread.Post(() => mainWindow.RestoreFromTray());
                }
            };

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
                        mainWindow.WindowState = WindowState.Minimized;
                    else
                        mainWindow.RestoreFromTray();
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

            var forceSetupArg = desktop.Args?.Any(a => string.Equals(a, "--setup", StringComparison.OrdinalIgnoreCase)) == true;
            var demoUpdateArg = desktop.Args?.Any(a => string.Equals(a, "--demo-update", StringComparison.OrdinalIgnoreCase)) == true;
            string? initialSectionArg = null;
            string? initialSettingsTabArg = null;
            if (desktop.Args is { Length: > 1 })
            {
                for (var i = 0; i < desktop.Args.Length - 1; i++)
                {
                    if (string.Equals(desktop.Args[i], "--section", StringComparison.OrdinalIgnoreCase))
                        initialSectionArg = desktop.Args[i + 1];
                    else if (string.Equals(desktop.Args[i], "--settings-tab", StringComparison.OrdinalIgnoreCase))
                        initialSettingsTabArg = desktop.Args[i + 1];
                }
            }
            var packFileArg = desktop.Args?.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a) &&
                (a.EndsWith(".dlpack", StringComparison.OrdinalIgnoreCase) || a.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(a));
            var shouldRunOnboarding = forceSetupArg || !cfg.Launcher.HasCompletedOnboarding;

            desktop.MainWindow = mainWindow;
            mainWindow.Show();
            splash.Close();

            if (!string.IsNullOrWhiteSpace(themeFallbackWarning))
                Notify("Фолбэк темы", themeFallbackWarning, Models.WarningSeverity.Warning);

            if (shouldRunOnboarding)
            {
                ShowOnboardingWizard();
            }

            if (demoUpdateArg)
            {
                mainVm.PresentAvailableUpdate(new UpdateCheckResult(
                    IsUpdateAvailable: true,
                    CurrentVersion: UpdateService.CurrentVersionString,
                    LatestVersion: "4.1.0",
                    ReleaseNotes: "• Автообновление в 1 клик через GitHub Releases API\n• Поддержка сборок Linux (.AppImage/.deb/.rpm) и macOS (.dmg)\n• Шаринг модпаков .dlpack двойным кликом с автосозданием профиля\n• Чистая структура папки установки: DLLauncher.exe, data/, game/",
                    ReleaseUrl: UpdateService.ReleasesPageUrl,
                    AssetDownloadUrl: UpdateService.ReleasesPageUrl,
                    AssetFileName: "DLLauncher-win-x64.exe",
                    ErrorMessage: null,
                    AssetSizeBytes: 23_800_000), forceOpenModal: true);
            }

            if (!string.IsNullOrWhiteSpace(initialSettingsTabArg))
            {
                _ = RunSafeAsync("InitialSettingsTab", () => mainVm.OpenSettingsTabAsync(initialSettingsTabArg), logger);
            }
            else if (!string.IsNullOrWhiteSpace(initialSectionArg))
            {
                _ = RunSafeAsync("InitialSection", () => mainVm.NavigateCommand.ExecuteAsync(initialSectionArg), logger);
            }

            if (!string.IsNullOrWhiteSpace(packFileArg))
            {
                _ = RunSafeAsync("ShellDlPackImport", () => mainVm.ImportDlPackFromShellArgAsync(packFileArg), logger);
            }

            logger.Info("Startup", $"Окно открыто за {sw.ElapsedMilliseconds} мс (Lazy Load активен).");

            // Safe guarded background initialization (zero unobserved task exceptions)
            _ = Task.Run(() =>
            {
                try
                {
                    embeddedSkinServer.Start();
                    logger.Info("SkinEngine", embeddedSkinServer.IsRunning
                        ? $"Встроенный скин-сервер активен на {embeddedSkinServer.BaseUrl}"
                        : "Встроенный скин-сервер не запущен (порт недоступен).");
                }
                catch (Exception ex)
                {
                    logger.Warn("SkinEngine", $"Ошибка запуска встроенного скин-сервера: {ex.Message}");
                }
            });

            _ = RunSafeAsync("HomeInit", () => mainVm.InitializeHomeAsync(), logger);

            if (cfg.Launcher.AutoCheckUpdates && !demoUpdateArg)
            {
                var updatePollCts = new System.Threading.CancellationTokenSource();
                desktop.Exit += (_, _) => { try { updatePollCts.Cancel(); updatePollCts.Dispose(); } catch { } };
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(2200, updatePollCts.Token);
                        while (!updatePollCts.IsCancellationRequested)
                        {
                            var res = await updateService.CheckForUpdatesAsync(updatePollCts.Token);
                            if (res.IsUpdateAvailable)
                            {
                                logger.Info("Updates", $"Найдено обновление v{res.LatestVersion} (текущая v{res.CurrentVersion}).");
                                mainVm.PresentAvailableUpdate(res, forceOpenModal: false);
                                break;
                            }
                            await Task.Delay(TimeSpan.FromMinutes(45), updatePollCts.Token);
                        }
                    }
                    catch (OperationCanceledException) { /* clean shutdown */ }
                    catch (Exception ex)
                    {
                        logger.Warn("Updates", $"Автопроверка обновлений пропущена: {ex.Message}");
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

    private static async Task RunSafeAsync(string area, Func<Task> action, LauncherLogger logger)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            logger.Warn(area, $"Фоновая операция завершилась с предупреждением: {ex.Message}");
        }
    }
}
