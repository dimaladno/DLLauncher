using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("DL Launcher Setup")]
[assembly: AssemblyDescription("Официальный установщик, мастер восстановления и деинсталлятор DL Launcher")]
[assembly: AssemblyCompany("dimaladno")]
[assembly: AssemblyProduct("DL Launcher")]
[assembly: AssemblyVersion("4.1.0.0")]
[assembly: AssemblyFileVersion("4.1.0.0")]

namespace DLLauncher.Setup
{
    internal static class SetupProgram
    {
        public const string VersionText = "4.1.0";
        public const string WebsiteUrl = "https://dimaladno.github.io/DLLauncher/";
        public const long DefaultMinFreeBytes = 120L * 1024L * 1024L;

        [DllImport("shell32.dll")]
        internal static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var cli = CliArgs.Parse(args);
            if (cli.HasSilentAction)
                return RunSilentCli(cli);

            if (!string.IsNullOrEmpty(cli.CaptureScreen))
            {
                using (var form = new SetupWizardForm(cli))
                    form.CaptureScreenAndExit(cli.CaptureScreen, cli.CaptureOutputPath);
                return 0;
            }

            Application.Run(new SetupWizardForm(cli));
            return 0;
        }

        private static int RunSilentCli(CliArgs cli)
        {
            try
            {
                Action<string> log = msg => Console.WriteLine(msg);
                var targetDir = string.IsNullOrWhiteSpace(cli.TargetDir)
                    ? InstallerEngine.DefaultInstallDir
                    : cli.TargetDir;

                if (cli.SilentInstall)
                {
                    var opts = new InstallOptions
                    {
                        TargetDir = targetDir, ThemeKey = "Midnight", Language = "Ru", RamPreset = "Balanced",
                        AutoDetectJava = true, CreateDesktopShortcut = cli.DesktopShortcut,
                        CreateStartMenuShortcut = cli.StartMenuShortcut, RegisterFileAssociations = cli.FileAssoc,
                        LaunchAfterInstall = false, MinFreeBytes = cli.MinFreeBytes,
                        ShortcutsRootOverride = cli.ShortcutsRootOverride, SkipRegistry = cli.SkipRegistry,
                        SimulateCancelAtStage = cli.SimulateCancelStage
                    };

                    var cts = new CancellationTokenSource();
                    var res = InstallerEngine.ExecuteInstallOrUpgrade(opts, (pct, st, stepIdx) =>
                    {
                        if (opts.SimulateCancelAtStage > 0 && stepIdx >= opts.SimulateCancelAtStage)
                            cts.Cancel();
                    }, log, cts.Token);

                    Console.WriteLine("RESULT:" + res.Status + "|" + res.Summary);
                    return res.Success ? 0 : (res.Cancelled ? 2 : 1);
                }

                if (cli.SilentRepair)
                {
                    var res = InstallerEngine.ExecuteRepair(
                        targetDir, cli.ShortcutsRootOverride, cli.SkipRegistry,
                        (pct, st, stepIdx) => { }, log, CancellationToken.None);
                    Console.WriteLine("RESULT:" + res.Status + "|" + res.Summary);
                    return res.Success ? 0 : 1;
                }

                if (cli.SilentUninstall)
                {
                    var res = InstallerEngine.ExecuteUninstall(
                        targetDir, cli.PurgeData, cli.ShortcutsRootOverride, cli.SkipRegistry,
                        (pct, st) => { }, log);
                    Console.WriteLine("RESULT:" + res.Status + "|" + res.Summary);
                    return res.Success ? 0 : 1;
                }
                return 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR:" + ex.Message);
                return 1;
            }
        }
    }

    internal sealed partial class SetupWizardForm : Form
    {
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int WinW = 780;
        private const int WinH = 560;
        private const int PageWelcome = 0;
        private const int PageLocation = 1;
        private const int PageOptions = 2;
        private const int PageProgress = 3;
        private const int PageDone = 4;
        private const int PageMaintenance = 5;
        private const int PageUninstall = 6;
        private const int PageUninstallDone = 7;

        private readonly WizardThemeDef[] _themes = new[]
        {
            new WizardThemeDef("Midnight",   "Obsidian Prism", "#06080E", "#0E1320", "#3B82F6", "#22D3EE", "#F8FAFC", "#8A9BB3", false),
            new WizardThemeDef("Golden",     "Obsidian Gold",  "#060608", "#121116", "#F59E0B", "#FCD34D", "#FAF8F5", "#9C948A", false),
            new WizardThemeDef("CyberNight", "Cyber Crimson",  "#07050A", "#130D16", "#F43F5E", "#22D3EE", "#FFF1F2", "#A48D9A", false),
            new WizardThemeDef("Aurora",     "Borealis",       "#040A0E", "#0B1820", "#10B981", "#5EEAD4", "#F0FDFA", "#84ABA6", false),
            new WizardThemeDef("Sakura",     "Sakura Noir",    "#090509", "#160E18", "#EC4899", "#F9A8D4", "#FDF2F8", "#AB8FA1", false),
            new WizardThemeDef("Light",      "Alabaster",      "#F4F6FB", "#FFFFFF", "#2563EB", "#0284C7", "#090D16", "#64748B", true)
        };

        private readonly CliArgs _cli;
        private readonly ExistingInstallInfo _existing;
        private readonly List<DetectedLauncherSource> _detectedSources = new List<DetectedLauncherSource>();

        private WizardThemeDef _theme;
        private string _lang = "Ru";
        private string _pcPreset = "Balanced";
        private bool _isBusy;
        private CancellationTokenSource _opCts;
        private OperationResult _lastResult;

        private readonly Panel _topBar;
        private readonly Label _lblTopStep;
        private readonly ModernButton _btnMin, _btnClose;
        private readonly Panel[] _pages = new Panel[8];

        private MinimalThemeTile[] _themeTiles;
        private Label _lblWelcomeSys;
        private RoundedPathBox _pathBox;
        private Label _lblLocSpace, _lblLocWrite, _lblLocExisting, _lblLocError;
        private ModernButton _btnLocNext;
        private ToggleRowControl _swDesktop, _swStartMenu, _swLaunchAfter, _swFileAssoc, _swSmartImport;
        private SegmentedPill _langRuPill, _langEnPill, _pcLowPill, _pcBalPill, _pcMaxPill;
        private Label _lblProgTitle, _lblProgStage, _lblProgPercent;
        private ThinProgressBar _progBar;
        private Label[] _stepLabels = new Label[5];
        private TextBox _txtLog;
        private ModernButton _btnToggleLog, _btnCancelOp;
        private bool _logVisible;
        private Label _lblDoneTitle, _lblDoneVersion, _lblDoneSummary;
        private ModernButton _btnLaunchNow, _btnOpenFolder, _btnFinishClose;
        private Label _lblMaintSub;
        private ActionOptionCard _cardMaintUpgrade, _cardMaintRepair, _cardMaintUninstall;
        private int _maintChoice;
        private ActionOptionCard _cardUninstStd, _cardUninstFull;
        private SurfaceCard _fullConfirmCard;
        private CheckBox _chkConfirmFull;
        private ModernButton _btnUninstRun;
        private bool _uninstFullSelected;
        private Label _lblUninstDoneSummary;
        private TextBox _txtUninstReport;

        public SetupWizardForm(CliArgs cli)
        {
            _cli = cli ?? new CliArgs();
            _theme = _themes[0];
            _existing = InstallerEngine.DetectExisting(_cli.TargetDir, _cli.SkipRegistry);
            ScanExistingLaunchers();

            Text = "DL Launcher Setup v" + SetupProgram.VersionText;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(WinW, WinH);
            BackColor = _theme.BgColor;
            ForeColor = _theme.TextColor;
            DoubleBuffered = true;

            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            _topBar = new Panel { Location = new Point(0, 0), Size = new Size(WinW, 48), BackColor = Color.Transparent };
            _topBar.MouseDown += OnHeaderMouseDown;

            var miniLogo = new PictureBox { Image = Gdi.GetLogoImage(), SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(22, 12), Size = new Size(24, 24), BackColor = Color.Transparent };
            miniLogo.MouseDown += OnHeaderMouseDown;
            var lblBrand = new Label { Text = "DL Launcher  ·  v" + SetupProgram.VersionText, Font = Gdi.MakeFont(9.2f, FontStyle.Bold), Location = new Point(54, 14), AutoSize = true, BackColor = Color.Transparent };
            lblBrand.MouseDown += OnHeaderMouseDown;
            _lblTopStep = new Label { Text = "", Font = Gdi.MakeFont(8.4f, FontStyle.Regular), Location = new Point(250, 15), Size = new Size(430, 20), TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent };
            _lblTopStep.MouseDown += OnHeaderMouseDown;

            _btnMin = new ModernButton("—", false, false, true) { Location = new Point(WinW - 76, 10), Size = new Size(30, 28) };
            _btnMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            _btnClose = new ModernButton("✕", false, true, true) { Location = new Point(WinW - 42, 10), Size = new Size(30, 28) };
            _btnClose.Click += (s, e) => { if (!_isBusy) Close(); else RequestCancelOperation(); };

            _topBar.Controls.AddRange(new Control[] { miniLogo, lblBrand, _lblTopStep, _btnMin, _btnClose });
            Controls.Add(_topBar);

            BuildPageWelcome();
            BuildPageLocation();
            BuildPageOptions();
            BuildPageProgress();
            BuildPageDone();
            BuildPageMaintenance();
            BuildPageUninstall();
            BuildPageUninstallDone();

            foreach (var p in _pages) Controls.Add(p);
            _topBar.BringToFront();
            ApplyTheme(_theme);

            if (_cli.ForceUninstall) ShowPage(PageUninstall);
            else if (_cli.ForceRepair) { ShowPage(PageProgress); Shown += async (s, e) => await StartRepairFlowAsync(); }
            else if (_cli.ForceMaintenance || (_existing.IsInstalled && !_cli.ForceFresh)) ShowPage(PageMaintenance);
            else ShowPage(PageWelcome);
        }

        public void CaptureScreenAndExit(string screenName, string outPath)
        {
            if (string.Equals(screenName, "welcome", StringComparison.OrdinalIgnoreCase)) ShowPage(PageWelcome);
            else if (string.Equals(screenName, "location", StringComparison.OrdinalIgnoreCase)) { RefreshLocationValidation(); ShowPage(PageLocation); }
            else if (string.Equals(screenName, "options", StringComparison.OrdinalIgnoreCase)) ShowPage(PageOptions);
            else if (string.Equals(screenName, "progress", StringComparison.OrdinalIgnoreCase))
            {
                ShowPage(PageProgress);
                UpdateProgressUi(68f, "Распаковка DL Launcher (16.4 МБ)…", 2);
                AppendLog("[1/5] Проверка системы: Windows 11 · 64-bit (x64) OK");
                AppendLog("[2/5] Создание структуры каталогов (DLLauncher.exe, data/, game/)…");
                AppendLog("[3/5] Распаковка встроенного пакета DLLauncher.exe.gz…");
            }
            else if (string.Equals(screenName, "done", StringComparison.OrdinalIgnoreCase))
            {
                _lblDoneSummary.Text = "C:\\Games\\DLLauncher\nУстановлено DL Launcher v" + SetupProgram.VersionText + " · SHA-256 проверен";
                ShowPage(PageDone);
            }
            else if (string.Equals(screenName, "maintenance", StringComparison.OrdinalIgnoreCase)) ShowPage(PageMaintenance);
            else if (string.Equals(screenName, "uninstall", StringComparison.OrdinalIgnoreCase)) ShowPage(PageUninstall);
            else if (string.Equals(screenName, "uninstall-full", StringComparison.OrdinalIgnoreCase))
            {
                ShowPage(PageUninstall);
                SelectUninstallMode(true);
            }

            Show();
            PerformLayout();
            Application.DoEvents();
            Refresh();
            Application.DoEvents();
            using (var bmp = new Bitmap(WinW, WinH, PixelFormat.Format32bppArgb))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, WinW, WinH));
                var dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                bmp.Save(outPath, ImageFormat.Png);
            }
            Close();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int)); } catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(_theme.BgColor)) g.FillRectangle(bg, 0, 0, Width, Height);

            Color gridCol = _theme.IsLight ? Color.FromArgb(9, 15, 23, 42) : Color.FromArgb(8, 255, 255, 255);
            using (var gridPen = new Pen(gridCol, 1f))
                for (int x = 156; x < Width; x += 156) g.DrawLine(gridPen, x, 48, x, Height);

            Gdi.DrawSoftGlow(g, Width * 0.5f, 44f, 300f, 160f, _theme.AccentColor, _theme.IsLight ? 20 : 38);

            Color barLine = _theme.IsLight ? Color.FromArgb(20, 15, 23, 42) : Color.FromArgb(18, 255, 255, 255);
            using (var pen = new Pen(barLine, 1f)) g.DrawLine(pen, 0, 48, Width, 48);

            Color rimCol = _theme.IsLight ? Color.FromArgb(36, 15, 23, 42) : Color.FromArgb(32, 255, 255, 255);
            using (var rim = new Pen(rimCol, 1f)) g.DrawRectangle(rim, 0, 0, Width - 1, Height - 1);
        }

        private Panel CreatePagePanel()
        {
            var p = new Panel { Location = new Point(0, 48), Size = new Size(WinW, WinH - 48), Visible = false, BackColor = Color.Transparent };
            p.MouseDown += OnHeaderMouseDown;
            return p;
        }

        private async Task StartInstallFlowAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            _opCts = new CancellationTokenSource();
            _txtLog.Clear();
            _lblProgTitle.Text = "Установка DL Launcher v" + SetupProgram.VersionText;
            _btnCancelOp.Enabled = true;
            ResetSteps(false);
            ShowPage(PageProgress);

            var opts = new InstallOptions
            {
                TargetDir = _pathBox.PathText.Trim(), ThemeKey = _theme.Key, Language = _lang, RamPreset = _pcPreset,
                AutoDetectJava = true, CreateDesktopShortcut = _swDesktop.Checked, CreateStartMenuShortcut = _swStartMenu.Checked,
                RegisterFileAssociations = _swFileAssoc.Checked, LaunchAfterInstall = _swLaunchAfter.Checked,
                SmartImport = _swSmartImport.Checked && _detectedSources.Count > 0,
                SmartImportSourcePath = _detectedSources.Count > 0 ? _detectedSources[0].BasePath : null,
                MinFreeBytes = _cli.MinFreeBytes, ShortcutsRootOverride = _cli.ShortcutsRootOverride, SkipRegistry = _cli.SkipRegistry
            };

            var res = await Task.Run(() => InstallerEngine.ExecuteInstallOrUpgrade(
                opts,
                (pct, stage, stepIdx) => BeginInvoke((Action)(() => UpdateProgressUi(pct, stage, stepIdx))),
                line => BeginInvoke((Action)(() => AppendLog(line))),
                _opCts.Token));

            _isBusy = false;
            _lastResult = res;

            if (res.Success)
            {
                _lblDoneTitle.Text = res.PreservedUserData ? "Обновление завершено" : "Установка завершена";
                _lblDoneVersion.Text = "DL Launcher v" + SetupProgram.VersionText + " готов к работе";
                _lblDoneSummary.Text = res.InstallDir + "\n" + res.Summary;
                ShowPage(PageDone);
                if (opts.LaunchAfterInstall) { await Task.Delay(350); LaunchInstalledExe(); }
            }
            else if (res.Cancelled)
            {
                MessageBox.Show(this, res.Summary, "Установка отменена", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ShowPage(PageLocation);
            }
            else
            {
                _logVisible = true; _txtLog.Visible = true; _btnToggleLog.Text = "Скрыть журнал ▴";
                MessageBox.Show(this, "Ошибка установки:\n" + res.Summary, "DL Launcher Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ShowPage(PageLocation);
            }
        }

        private async Task StartRepairFlowAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            _opCts = new CancellationTokenSource();
            _txtLog.Clear();
            _lblProgTitle.Text = "Восстановление DL Launcher v" + SetupProgram.VersionText;
            _btnCancelOp.Enabled = true;
            ResetSteps(true);
            ShowPage(PageProgress);

            var dir = !string.IsNullOrWhiteSpace(_cli.TargetDir) ? _cli.TargetDir : (_existing.InstallDir ?? InstallerEngine.DefaultInstallDir);
            var res = await Task.Run(() => InstallerEngine.ExecuteRepair(
                dir, _cli.ShortcutsRootOverride, _cli.SkipRegistry,
                (pct, stage, stepIdx) => BeginInvoke((Action)(() => UpdateProgressUi(pct, stage, stepIdx))),
                line => BeginInvoke((Action)(() => AppendLog(line))),
                _opCts.Token));

            _isBusy = false;
            _lastResult = res;

            if (res.Success)
            {
                _lblDoneTitle.Text = "Восстановление завершено";
                _lblDoneVersion.Text = "DL Launcher v" + SetupProgram.VersionText + " · Целостность подтверждена";
                _lblDoneSummary.Text = res.InstallDir + "\n" + res.Summary;
                ShowPage(PageDone);
            }
            else
            {
                MessageBox.Show(this, "Ошибка восстановления:\n" + res.Summary, "DL Launcher Repair", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ShowPage(PageMaintenance);
            }
        }

        private async Task StartUninstallFlowAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            _txtLog.Clear();
            _lblProgTitle.Text = "Удаление DL Launcher";
            _btnCancelOp.Enabled = false;
            ShowPage(PageProgress);

            var dir = !string.IsNullOrWhiteSpace(_cli.TargetDir) ? _cli.TargetDir : (_existing.InstallDir ?? InstallerEngine.DefaultInstallDir);
            bool purge = _uninstFullSelected && _chkConfirmFull.Checked;

            var res = await Task.Run(() => InstallerEngine.ExecuteUninstall(
                dir, purge, _cli.ShortcutsRootOverride, _cli.SkipRegistry,
                (pct, stage) => BeginInvoke((Action)(() => UpdateProgressUi(pct, stage, pct >= 95f ? 5 : (int)(pct / 20f)))),
                line => BeginInvoke((Action)(() => AppendLog(line)))));

            _isBusy = false;
            _lastResult = res;

            var sb = new StringBuilder();
            sb.AppendLine("Папка: " + dir);
            sb.AppendLine("Статус: " + (res.Success ? "Успешно" : "Ошибка — " + res.Summary));
            sb.AppendLine();
            sb.AppendLine("Удалено:");
            if (res.RemovedItems.Count == 0) sb.AppendLine("  (ничего не удалено)");
            foreach (var item in res.RemovedItems) sb.AppendLine("  ✓ " + item);
            sb.AppendLine();
            sb.AppendLine("Сохранено в безопасности:");
            if (res.PreservedItems.Count == 0) sb.AppendLine("  —");
            foreach (var item in res.PreservedItems) sb.AppendLine("  ● " + item);

            _lblUninstDoneSummary.Text = res.Summary;
            _txtUninstReport.Text = sb.ToString();
            ShowPage(PageUninstallDone);
        }

        private void RequestCancelOperation()
        {
            if (!_isBusy || _opCts == null || _opCts.IsCancellationRequested) return;
            _btnCancelOp.Enabled = false;
            _lblProgStage.Text = "Отмена операции и очистка временных файлов…";
            try { _opCts.Cancel(); } catch { }
        }

        private void LaunchInstalledExe()
        {
            if (_lastResult != null && !string.IsNullOrEmpty(_lastResult.InstalledExePath) && File.Exists(_lastResult.InstalledExePath))
                try { Process.Start(new ProcessStartInfo { FileName = _lastResult.InstalledExePath, WorkingDirectory = Path.GetDirectoryName(_lastResult.InstalledExePath), UseShellExecute = true }); } catch { }
        }

        private void ShowPage(int idx)
        {
            for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == idx;
            _lblTopStep.Text = idx <= PageDone ? string.Format("Шаг {0} из 5", idx + 1) : (idx == PageMaintenance ? "Обслуживание" : "Деинсталлятор");
            _topBar.BringToFront();
        }

        private void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, 0x2, 0); }
        }
    }
}