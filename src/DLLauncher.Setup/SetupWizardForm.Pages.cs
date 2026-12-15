using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace DLLauncher.Setup
{
    internal sealed partial class SetupWizardForm
    {
        private void BuildPageWelcome()
        {
            var p = CreatePagePanel();
            var logo = new PictureBox { Image = Gdi.GetLogoImage(), SizeMode = PictureBoxSizeMode.Zoom, Location = new Point((WinW - 72) / 2, 24), Size = new Size(72, 72), BackColor = Color.Transparent };
            var title = new Label { Text = "DL Launcher", Font = Gdi.MakeFont(22f, FontStyle.Bold), Location = new Point(0, 102), Size = new Size(WinW, 40), TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent };
            var sub = new Label { Text = "Версия " + SetupProgram.VersionText + "  ·  Чистая установка в 3 элемента (DLLauncher.exe, data/, game/)", Font = Gdi.MakeFont(9.4f, FontStyle.Regular), Location = new Point(40, 144), Size = new Size(WinW - 80, 24), TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent };

            var sysCheck = InstallerEngine.CheckSystemRequirements(_existing.InstallDir ?? InstallerEngine.DefaultInstallDir, _cli.MinFreeBytes, _cli.SkipRegistry);
            _lblWelcomeSys = new Label
            {
                Text = sysCheck.Is64BitOs ? ("✓  " + sysCheck.OsSummary + "  ·  Автономная локальная установка (интернет не требуется)") : ("!  " + sysCheck.ErrorMessage),
                Font = Gdi.MakeFont(8.7f, FontStyle.Bold), Location = new Point(56, 178), Size = new Size(WinW - 112, 24),
                TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent, Tag = sysCheck.Is64BitOs ? "ok" : "err"
            };

            var lblTheme = new Label { Text = "Стартовая тема оформления (применится к установщику и лаунчеру):", Font = Gdi.MakeFont(8.8f, FontStyle.Regular), Location = new Point(56, 224), Size = new Size(WinW - 112, 20), BackColor = Color.Transparent };

            _themeTiles = new MinimalThemeTile[_themes.Length];
            int tileW = 214, tileH = 52, gapX = 13, gapY = 12;
            for (int i = 0; i < _themes.Length; i++)
            {
                int col = i % 3, row = i / 3;
                var tile = new MinimalThemeTile(_themes[i]) { Location = new Point(56 + col * (tileW + gapX), 252 + row * (tileH + gapY)), Size = new Size(tileW, tileH), Selected = i == 0 };
                int idx = i;
                tile.Click += (s, e) => { for (int k = 0; k < _themeTiles.Length; k++) _themeTiles[k].Selected = k == idx; ApplyTheme(_themes[idx]); };
                _themeTiles[i] = tile;
                p.Controls.Add(tile);
            }

            var btnNext = new ModernButton("Начать установку →", true) { Location = new Point(WinW - 56 - 230, 434), Size = new Size(230, 44), Enabled = sysCheck.Is64BitOs };
            btnNext.Click += (s, e) => { RefreshLocationValidation(); ShowPage(PageLocation); };

            if (_existing.IsInstalled)
            {
                var btnMaint = new ModernButton("← Обслуживание", false) { Location = new Point(56, 434), Size = new Size(164, 44) };
                btnMaint.Click += (s, e) => ShowPage(PageMaintenance);
                p.Controls.Add(btnMaint);
            }

            p.Controls.AddRange(new Control[] { logo, title, sub, _lblWelcomeSys, lblTheme, btnNext });
            _pages[PageWelcome] = p;
        }

        private void BuildPageLocation()
        {
            var p = CreatePagePanel();
            var title = new Label { Text = "Выбор папки установки", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(56, 26), AutoSize = true, BackColor = Color.Transparent };
            var sub = new Label { Text = "Все файлы хранятся внутри выбранной папки — поддерживаются пробелы и кириллица.", Font = Gdi.MakeFont(9f, FontStyle.Regular), Location = new Point(56, 62), Size = new Size(WinW - 112, 22), BackColor = Color.Transparent };

            string initPath = !string.IsNullOrWhiteSpace(_cli.TargetDir) ? _cli.TargetDir : (_existing.IsInstalled ? _existing.InstallDir : InstallerEngine.DefaultInstallDir);
            _pathBox = new RoundedPathBox(initPath, _theme) { Location = new Point(56, 104), Size = new Size(WinW - 112, 48) };
            _pathBox.PathChanged += (s, e) => RefreshLocationValidation();
            _pathBox.BrowseButton.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "Выберите папку для установки DL Launcher";
                    dlg.SelectedPath = _pathBox.PathText;
                    if (dlg.ShowDialog(this) == DialogResult.OK) _pathBox.PathText = dlg.SelectedPath;
                }
            };

            var infoCard = new SurfaceCard(_theme) { Location = new Point(56, 170), Size = new Size(WinW - 112, 168) };
            _lblLocSpace = new Label { Location = new Point(18, 18), Size = new Size(WinW - 148, 24), Font = Gdi.MakeFont(9.2f, FontStyle.Bold), BackColor = Color.Transparent };
            _lblLocWrite = new Label { Location = new Point(18, 52), Size = new Size(WinW - 148, 24), Font = Gdi.MakeFont(9.0f, FontStyle.Regular), BackColor = Color.Transparent };
            _lblLocExisting = new Label { Location = new Point(18, 86), Size = new Size(WinW - 148, 24), Font = Gdi.MakeFont(9.0f, FontStyle.Regular), BackColor = Color.Transparent };
            var lblTree = new Label { Text = "Структура: DLLauncher.exe  ·  data\\ (настройки, темы)  ·  game\\ (миры, моды, ресурс-паки)", Location = new Point(18, 124), Size = new Size(WinW - 148, 24), Font = Gdi.MakeFont(8.4f, FontStyle.Regular), BackColor = Color.Transparent };
            infoCard.Controls.AddRange(new Control[] { _lblLocSpace, _lblLocWrite, _lblLocExisting, lblTree });

            _lblLocError = new Label { Text = "", Font = Gdi.MakeFont(9.0f, FontStyle.Bold), Location = new Point(56, 352), Size = new Size(WinW - 112, 44), BackColor = Color.Transparent, Tag = "err" };

            var btnBack = new ModernButton("← Назад", false) { Location = new Point(56, 434), Size = new Size(132, 44) };
            btnBack.Click += (s, e) => ShowPage(PageWelcome);
            _btnLocNext = new ModernButton("Далее →", true) { Location = new Point(WinW - 56 - 190, 434), Size = new Size(190, 44) };
            _btnLocNext.Click += (s, e) => { if (RefreshLocationValidation()) ShowPage(PageOptions); };

            p.Controls.AddRange(new Control[] { title, sub, _pathBox, infoCard, _lblLocError, btnBack, _btnLocNext });
            _pages[PageLocation] = p;
        }

        private bool RefreshLocationValidation()
        {
            var check = InstallerEngine.CheckSystemRequirements(_pathBox.PathText.Trim(), _cli.MinFreeBytes, _cli.SkipRegistry);
            _lblLocSpace.Text = check.HasEnoughSpace ? ("✓  " + check.DiskSummary) : ("✕  " + (string.IsNullOrEmpty(check.DiskSummary) ? "Недостаточно свободного места на диске" : check.DiskSummary));
            _lblLocSpace.Tag = check.HasEnoughSpace ? "ok" : "err";
            _lblLocWrite.Text = check.IsWritable ? "✓  Права записи в папку подтверждены (права администратора не требуются)" : "✕  Нет прав записи в выбранную папку";
            _lblLocWrite.Tag = check.IsWritable ? "ok" : "err";
            _lblLocExisting.Text = check.HasExistingInstall
                ? string.Format("↻  Обнаружена версия {0} — будет выполнено обновление с сохранением всех данных", check.ExistingVersion)
                : "●  Будет выполнена чистая установка DL Launcher v" + SetupProgram.VersionText;

            bool ok = check.Is64BitOs && check.IsPathValid && check.HasEnoughSpace && check.IsWritable;
            _lblLocError.Text = ok ? string.Empty : (check.ErrorMessage ?? "Невозможно установить в выбранную папку.");
            _btnLocNext.Enabled = ok;
            ApplySemanticColors();
            return ok;
        }

        private void BuildPageOptions()
        {
            var p = CreatePagePanel();
            var title = new Label { Text = "Параметры установки", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(56, 20), AutoSize = true, BackColor = Color.Transparent };

            _swDesktop = new ToggleRowControl("Создать ярлык на рабочем столе", "Быстрый запуск DL Launcher с фирменной иконкой", true, _theme) { Location = new Point(56, 62), Size = new Size(WinW - 112, 48) };
            _swStartMenu = new ToggleRowControl("Создать ярлык в меню «Пуск»", "Удобный поиск в меню Windows", true, _theme) { Location = new Point(56, 118), Size = new Size(WinW - 112, 48) };
            _swLaunchAfter = new ToggleRowControl("Запустить DL Launcher после установки", "Автоматически открыть лаунчер по завершении мастера", true, _theme) { Location = new Point(56, 174), Size = new Size(WinW - 112, 48) };
            _swFileAssoc = new ToggleRowControl("Ассоциация сборок .dlpack и .mrpack", "Установка модпаков друзей двойным кликом", true, _theme) { Location = new Point(56, 230), Size = new Size(WinW - 112, 48) };

            string subImport = _detectedSources.Count > 0 ? BuildDetectedSummary() + " → game\\" : "Другие лаунчеры с модами не обнаружены";
            _swSmartImport = new ToggleRowControl("Перенести моды и миры из других лаунчеров", subImport, false, _theme) { Location = new Point(56, 286), Size = new Size(WinW - 112, 48), Enabled = _detectedSources.Count > 0 };

            _langRuPill = new SegmentedPill("Русский", _theme) { Location = new Point(56, 352), Size = new Size(112, 36), Active = true };
            _langEnPill = new SegmentedPill("English", _theme) { Location = new Point(176, 352), Size = new Size(112, 36), Active = false };
            _langRuPill.Click += (s, e) => { _lang = "Ru"; _langRuPill.Active = true; _langEnPill.Active = false; };
            _langEnPill.Click += (s, e) => { _lang = "En"; _langRuPill.Active = false; _langEnPill.Active = true; };

            bool isWeakPc = Environment.ProcessorCount <= 2;
            _pcPreset = isWeakPc ? "Low" : "Balanced";
            _pcLowPill = new SegmentedPill("2 ГБ RAM", _theme) { Location = new Point(366, 352), Size = new Size(112, 36), Active = isWeakPc };
            _pcBalPill = new SegmentedPill("4 ГБ RAM", _theme) { Location = new Point(486, 352), Size = new Size(112, 36), Active = !isWeakPc };
            _pcMaxPill = new SegmentedPill("6 ГБ RAM", _theme) { Location = new Point(606, 352), Size = new Size(118, 36), Active = false };
            _pcLowPill.Click += (s, e) => SelectPcPreset("Low");
            _pcBalPill.Click += (s, e) => SelectPcPreset("Balanced");
            _pcMaxPill.Click += (s, e) => SelectPcPreset("Max");

            var btnBack = new ModernButton("← Назад", false) { Location = new Point(56, 434), Size = new Size(132, 44) };
            btnBack.Click += (s, e) => ShowPage(PageLocation);
            var btnInstall = new ModernButton("Установить", true) { Location = new Point(WinW - 56 - 220, 434), Size = new Size(220, 44) };
            btnInstall.Click += async (s, e) => await StartInstallFlowAsync();

            p.Controls.AddRange(new Control[] { title, _swDesktop, _swStartMenu, _swLaunchAfter, _swFileAssoc, _swSmartImport, _langRuPill, _langEnPill, _pcLowPill, _pcBalPill, _pcMaxPill, btnBack, btnInstall });
            _pages[PageOptions] = p;
        }

        private void BuildPageProgress()
        {
            var p = CreatePagePanel();
            _lblProgTitle = new Label { Text = "Установка DL Launcher v" + SetupProgram.VersionText, Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(56, 24), Size = new Size(WinW - 112, 34), BackColor = Color.Transparent };
            _lblProgStage = new Label { Text = "Подготовка…", Font = Gdi.MakeFont(10.0f, FontStyle.Bold), Location = new Point(56, 70), Size = new Size(560, 24), BackColor = Color.Transparent };
            _lblProgPercent = new Label { Text = "0%", Font = Gdi.MakeFont(11f, FontStyle.Bold), Location = new Point(WinW - 56 - 90, 68), Size = new Size(90, 26), TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent };
            _progBar = new ThinProgressBar(_theme) { Location = new Point(56, 102), Size = new Size(WinW - 112, 10) };

            var stepsCard = new SurfaceCard(_theme) { Location = new Point(56, 128), Size = new Size(WinW - 112, 152) };
            string[] stageNames = new[] { "Проверка системы, места и прав записи", "Создание чистой структуры папок (data/ и game/)", "Распаковка DL Launcher и проверка SHA-256", "Конфигурация и сохранение пользовательских данных", "Ярлыки и регистрация в Windows" };
            for (int i = 0; i < 5; i++)
            {
                _stepLabels[i] = new Label { Text = "○  " + stageNames[i], Tag = stageNames[i], Font = Gdi.MakeFont(9.0f, FontStyle.Regular), Location = new Point(16, 14 + i * 26), Size = new Size(WinW - 144, 22), BackColor = Color.Transparent };
                stepsCard.Controls.Add(_stepLabels[i]);
            }

            _txtLog = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 8.5f), Location = new Point(56, 294), Size = new Size(WinW - 112, 122), Visible = false };
            _btnToggleLog = new ModernButton("Подробный журнал ▾", false) { Location = new Point(56, 434), Size = new Size(192, 44) };
            _btnToggleLog.Click += (s, e) => { _logVisible = !_logVisible; _txtLog.Visible = _logVisible; _btnToggleLog.Text = _logVisible ? "Скрыть журнал ▴" : "Подробный журнал ▾"; };
            _btnCancelOp = new ModernButton("Отменить", false, true) { Location = new Point(WinW - 56 - 150, 434), Size = new Size(150, 44) };
            _btnCancelOp.Click += (s, e) => RequestCancelOperation();

            p.Controls.AddRange(new Control[] { _lblProgTitle, _lblProgStage, _lblProgPercent, _progBar, stepsCard, _txtLog, _btnToggleLog, _btnCancelOp });
            _pages[PageProgress] = p;
        }

        private void BuildPageDone()
        {
            var p = CreatePagePanel();
            var logo = new PictureBox { Image = Gdi.GetLogoImage(), SizeMode = PictureBoxSizeMode.Zoom, Location = new Point((WinW - 76) / 2, 56), Size = new Size(76, 76), BackColor = Color.Transparent };
            _lblDoneTitle = new Label { Text = "Установка завершена", Font = Gdi.MakeFont(21f, FontStyle.Bold), Location = new Point(0, 148), Size = new Size(WinW, 38), TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent };
            _lblDoneVersion = new Label { Text = "DL Launcher v" + SetupProgram.VersionText + " готов к работе", Font = Gdi.MakeFont(10.0f, FontStyle.Bold), Location = new Point(0, 192), Size = new Size(WinW, 24), TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent, Tag = "ok" };
            _lblDoneSummary = new Label { Text = "", Font = Gdi.MakeFont(9.3f, FontStyle.Regular), Location = new Point(64, 232), Size = new Size(WinW - 128, 66), TextAlign = ContentAlignment.TopCenter, BackColor = Color.Transparent };

            _btnLaunchNow = new ModernButton("Запустить DL Launcher", true) { Location = new Point(140, 344), Size = new Size(224, 46) };
            _btnLaunchNow.Click += (s, e) => { LaunchInstalledExe(); Close(); };
            _btnOpenFolder = new ModernButton("Открыть папку", false) { Location = new Point(378, 344), Size = new Size(146, 46) };
            _btnOpenFolder.Click += (s, e) => { if (_lastResult != null && !string.IsNullOrEmpty(_lastResult.InstallDir) && Directory.Exists(_lastResult.InstallDir)) try { Process.Start("explorer.exe", _lastResult.InstallDir); } catch { } };
            _btnFinishClose = new ModernButton("Готово", false) { Location = new Point(538, 344), Size = new Size(102, 46) };
            _btnFinishClose.Click += (s, e) => Close();

            p.Controls.AddRange(new Control[] { logo, _lblDoneTitle, _lblDoneVersion, _lblDoneSummary, _btnLaunchNow, _btnOpenFolder, _btnFinishClose });
            _pages[PageDone] = p;
        }

        private void BuildPageMaintenance()
        {
            var p = CreatePagePanel();
            var title = new Label { Text = "Управление установкой DL Launcher", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(56, 24), AutoSize = true, BackColor = Color.Transparent };
            _lblMaintSub = new Label { Text = string.Format("Обнаружена версия {0} в {1}  ·  Миров: {2}, модов: {3}", _existing.InstalledVersion ?? "—", _existing.InstallDir ?? InstallerEngine.DefaultInstallDir, _existing.SavesCount, _existing.ModsCount), Font = Gdi.MakeFont(9.0f, FontStyle.Regular), Location = new Point(56, 62), Size = new Size(WinW - 112, 24), BackColor = Color.Transparent };

            _cardMaintUpgrade = new ActionOptionCard("Обновить / Переустановить до v" + SetupProgram.VersionText, "Безопасно обновит исполняемый файл с проверкой SHA-256. Все аккаунты, профили, моды и миры сохранятся.", "РЕКОМЕНДУЕТСЯ", _theme) { Location = new Point(56, 108), Size = new Size(WinW - 112, 84), Selected = true };
            _cardMaintRepair = new ActionOptionCard("Восстановить установку (Repair)", "Проверит SHA-256 файлов, восстановит повреждённый EXE, папки, config.json из .bak и ярлыки без потери данных.", "REPAIR", _theme) { Location = new Point(56, 206), Size = new Size(WinW - 112, 84) };
            _cardMaintUninstall = new ActionOptionCard("Удалить DL Launcher", "Откроет мастер удаления с выбором обычного или полного удаления и защитой игровых миров.", "УДАЛЕНИЕ", _theme, true) { Location = new Point(56, 304), Size = new Size(WinW - 112, 84) };

            _cardMaintUpgrade.Click += (s, e) => SelectMaint(0);
            _cardMaintRepair.Click += (s, e) => SelectMaint(1);
            _cardMaintUninstall.Click += (s, e) => SelectMaint(2);

            var btnExit = new ModernButton("Закрыть", false) { Location = new Point(56, 434), Size = new Size(130, 44) };
            btnExit.Click += (s, e) => Close();
            var btnContinue = new ModernButton("Продолжить →", true) { Location = new Point(WinW - 56 - 210, 434), Size = new Size(210, 44) };
            btnContinue.Click += async (s, e) => { if (_maintChoice == 0) ShowPage(PageWelcome); else if (_maintChoice == 1) await StartRepairFlowAsync(); else ShowPage(PageUninstall); };

            p.Controls.AddRange(new Control[] { title, _lblMaintSub, _cardMaintUpgrade, _cardMaintRepair, _cardMaintUninstall, btnExit, btnContinue });
            _pages[PageMaintenance] = p;
        }

        private void BuildPageUninstall()
        {
            var p = CreatePagePanel();
            var title = new Label { Text = "Удаление DL Launcher", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(56, 20), AutoSize = true, BackColor = Color.Transparent };
            var sub = new Label { Text = string.Format("Версия {0}  ·  {1}  ·  Игровые миры (game\\saves\\) и моды (game\\mods\\) НЕ удаляются.", _existing.InstalledVersion ?? SetupProgram.VersionText, _existing.InstallDir ?? InstallerEngine.DefaultInstallDir), Font = Gdi.MakeFont(8.8f, FontStyle.Regular), Location = new Point(56, 56), Size = new Size(WinW - 112, 24), BackColor = Color.Transparent };

            _cardUninstStd = new ActionOptionCard("Обычное удаление", "Удалит DLLauncher.exe, ярлыки установщика и запись Windows. Настройки (data\\), миры и моды (game\\) сохранятся.", "БЕЗОПАСНО", _theme) { Location = new Point(56, 94), Size = new Size(WinW - 112, 80), Selected = true };
            _cardUninstFull = new ActionOptionCard("Полное удаление данных лаунчера", "Удалит приложение и дополнительно очистит настройки, кэш, логи и темы в data\\. Миры и моды в game\\ останутся нетронутыми.", "ПОДТВЕРЖДЕНИЕ", _theme, true) { Location = new Point(56, 186), Size = new Size(WinW - 112, 80) };

            _cardUninstStd.Click += (s, e) => SelectUninstallMode(false);
            _cardUninstFull.Click += (s, e) => SelectUninstallMode(true);

            _fullConfirmCard = new SurfaceCard(_theme, true) { Location = new Point(56, 280), Size = new Size(WinW - 112, 132), Visible = false };
            var lblWarnTitle = new Label { Text = "Внимание: будут безвозвратно удалены данные DL Launcher:", Font = Gdi.MakeFont(9.0f, FontStyle.Bold), Location = new Point(16, 12), Size = new Size(WinW - 144, 22), BackColor = Color.Transparent, Tag = "err" };
            var lblWarnList = new Label { Text = "• data\\config.json и резервные копии конфигурации\n• data\\cache\\, data\\logs\\, data\\themes\\, data\\runtimes\\\n(Ваши игровые миры и моды в game\\ останутся в безопасности.)", Font = Gdi.MakeFont(8.3f, FontStyle.Regular), Location = new Point(16, 36), Size = new Size(WinW - 144, 52), BackColor = Color.Transparent };
            _chkConfirmFull = new CheckBox { Text = "Подтверждаю удаление настроек, кэша и логов DL Launcher", Font = Gdi.MakeFont(8.8f, FontStyle.Bold), Location = new Point(16, 96), Size = new Size(WinW - 144, 24), BackColor = Color.Transparent, ForeColor = Color.FromArgb(253, 164, 175) };
            _chkConfirmFull.CheckedChanged += (s, e) => UpdateUninstallButtonState();
            _fullConfirmCard.Controls.AddRange(new Control[] { lblWarnTitle, lblWarnList, _chkConfirmFull });

            var btnCancel = new ModernButton("Отмена", false) { Location = new Point(56, 434), Size = new Size(132, 44) };
            btnCancel.Click += (s, e) => { if (_cli.ForceUninstall) Close(); else ShowPage(PageMaintenance); };
            _btnUninstRun = new ModernButton("Удалить DL Launcher", false, false, false, true) { Location = new Point(WinW - 56 - 220, 434), Size = new Size(220, 44) };
            _btnUninstRun.Click += async (s, e) => await StartUninstallFlowAsync();

            p.Controls.AddRange(new Control[] { title, sub, _cardUninstStd, _cardUninstFull, _fullConfirmCard, btnCancel, _btnUninstRun });
            _pages[PageUninstall] = p;
        }

        private void BuildPageUninstallDone()
        {
            var p = CreatePagePanel();
            var title = new Label { Text = "Удаление завершено", Font = Gdi.MakeFont(19f, FontStyle.Bold), Location = new Point(56, 28), AutoSize = true, BackColor = Color.Transparent };
            _lblUninstDoneSummary = new Label { Text = "", Font = Gdi.MakeFont(9.3f, FontStyle.Regular), Location = new Point(56, 72), Size = new Size(WinW - 112, 42), BackColor = Color.Transparent };
            _txtUninstReport = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 8.8f), Location = new Point(56, 126), Size = new Size(WinW - 112, 284) };
            var btnClose = new ModernButton("Закрыть", true) { Location = new Point(WinW - 56 - 170, 434), Size = new Size(170, 44) };
            btnClose.Click += (s, e) => Close();
            p.Controls.AddRange(new Control[] { title, _lblUninstDoneSummary, _txtUninstReport, btnClose });
            _pages[PageUninstallDone] = p;
        }

        private void SelectMaint(int idx) { _maintChoice = idx; _cardMaintUpgrade.Selected = idx == 0; _cardMaintRepair.Selected = idx == 1; _cardMaintUninstall.Selected = idx == 2; }
        private void SelectUninstallMode(bool full) { _uninstFullSelected = full; _cardUninstStd.Selected = !full; _cardUninstFull.Selected = full; _fullConfirmCard.Visible = full; if (!full) _chkConfirmFull.Checked = false; UpdateUninstallButtonState(); }
        private void UpdateUninstallButtonState() { _btnUninstRun.Enabled = !_uninstFullSelected || _chkConfirmFull.Checked; }
        private void SelectPcPreset(string preset) { _pcPreset = preset; _pcLowPill.Active = preset == "Low"; _pcBalPill.Active = preset == "Balanced"; _pcMaxPill.Active = preset == "Max"; }

        private void ResetSteps(bool repair)
        {
            string[] names = repair
                ? new[] { "Диагностика установки и каталогов", "Проверка контрольной суммы SHA-256", "Восстановление повреждённых файлов", "Проверка и восстановление data\\config.json", "Восстановление ярлыков и записи Windows" }
                : new[] { "Проверка системы, места и прав записи", "Создание чистой структуры папок (data/ и game/)", "Распаковка DL Launcher и проверка SHA-256", "Конфигурация и сохранение пользовательских данных", "Ярлыки и регистрация в Windows" };
            for (int i = 0; i < 5; i++) { _stepLabels[i].Tag = names[i]; _stepLabels[i].Text = "○  " + names[i]; _stepLabels[i].ForeColor = _theme.MutedColor; }
            _progBar.Value = 0f; _progBar.Invalidate(); _lblProgPercent.Text = "0%";
        }

        private void UpdateProgressUi(float pct, string stage, int activeStep)
        {
            _progBar.Value = pct; _progBar.Invalidate();
            _lblProgPercent.Text = string.Format("{0:F0}%", Math.Max(0f, Math.Min(100f, pct)));
            _lblProgStage.Text = stage;
            for (int i = 0; i < 5; i++)
            {
                string label = _stepLabels[i].Tag as string ?? "";
                if (i < activeStep) { _stepLabels[i].Text = "✓  " + label; _stepLabels[i].ForeColor = Color.FromArgb(52, 211, 153); }
                else if (i == activeStep) { _stepLabels[i].Text = "●  " + label; _stepLabels[i].ForeColor = _theme.TextColor; }
                else { _stepLabels[i].Text = "○  " + label; _stepLabels[i].ForeColor = _theme.MutedColor; }
            }
        }

        private void AppendLog(string line) { _txtLog.AppendText(line + "\r\n"); }

        private void ScanExistingLaunchers()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var candidates = new[]
            {
                new[] { ".minecraft", Path.Combine(appData, ".minecraft") },
                new[] { "TLauncher", Path.Combine(appData, ".tlauncher", "legacy", "Minecraft", "game") },
                new[] { "Prism Launcher", Path.Combine(appData, "PrismLauncher", "instances") }
            };
            foreach (var c in candidates)
            {
                if (!Directory.Exists(c[1])) continue;
                int mods = Directory.Exists(Path.Combine(c[1], "mods")) ? Directory.GetFiles(Path.Combine(c[1], "mods"), "*.jar").Length : 0;
                int saves = Directory.Exists(Path.Combine(c[1], "saves")) ? Directory.GetDirectories(Path.Combine(c[1], "saves")).Length : 0;
                if (mods > 0 || saves > 0) _detectedSources.Add(new DetectedLauncherSource { Name = c[0], BasePath = c[1], ModsCount = mods, SavesCount = saves });
            }
        }

        private string BuildDetectedSummary()
        {
            var sb = new StringBuilder("Найдено: ");
            for (int i = 0; i < _detectedSources.Count; i++)
            {
                var s = _detectedSources[i];
                if (i > 0) sb.Append(", ");
                sb.AppendFormat("{0} ({1} мод., {2} мир.)", s.Name, s.ModsCount, s.SavesCount);
            }
            return sb.ToString();
        }

        private void ApplyTheme(WizardThemeDef t)
        {
            _theme = t; BackColor = t.BgColor; ForeColor = t.TextColor;
            ApplyThemeRecursive(_topBar, t);
            foreach (var p in _pages) if (p != null) ApplyThemeRecursive(p, t);
            ApplySemanticColors();
            Invalidate(true);
        }

        private void ApplySemanticColors()
        {
            Label[] sem = new[] { _lblWelcomeSys, _lblLocSpace, _lblLocWrite, _lblLocError, _lblDoneVersion };
            foreach (var lbl in sem)
            {
                if (lbl == null) continue;
                var tag = lbl.Tag as string;
                if (tag == "ok") lbl.ForeColor = _theme.IsLight ? Color.FromArgb(5, 150, 105) : Color.FromArgb(52, 211, 153);
                else if (tag == "err") lbl.ForeColor = _theme.IsLight ? Color.FromArgb(225, 29, 72) : Color.FromArgb(251, 113, 133);
            }
            if (_txtLog != null) { _txtLog.BackColor = _theme.SurfaceColor; _txtLog.ForeColor = _theme.MutedColor; }
            if (_txtUninstReport != null) { _txtUninstReport.BackColor = _theme.SurfaceColor; _txtUninstReport.ForeColor = _theme.TextColor; }
        }

        private static void ApplyThemeRecursive(Control parent, WizardThemeDef t)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is Label) { var tag = c.Tag as string; if (tag != "ok" && tag != "err") c.ForeColor = (c.Font != null && c.Font.Size <= 9.5f && !c.Font.Bold) ? t.MutedColor : t.TextColor; }
                else if (c is ModernButton) ((ModernButton)c).SetTheme(t);
                else if (c is ActionOptionCard) ((ActionOptionCard)c).SetTheme(t);
                else if (c is SurfaceCard) ((SurfaceCard)c).SetTheme(t);
                else if (c is RoundedPathBox) ((RoundedPathBox)c).SetTheme(t);
                else if (c is SegmentedPill) ((SegmentedPill)c).SetTheme(t);
                else if (c is ToggleRowControl) ((ToggleRowControl)c).SetTheme(t);
                else if (c is ThinProgressBar) ((ThinProgressBar)c).SetTheme(t);
                if (c.Controls.Count > 0) ApplyThemeRecursive(c, t);
            }
        }
    }
}