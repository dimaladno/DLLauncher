using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace DLLauncher.Setup
{
    internal static partial class InstallerEngine
    {
        public static OperationResult ExecuteRepair(
            string installDir,
            string shortcutsRootOverride,
            bool skipRegistry,
            Action<float, string, int> reportProgress,
            Action<string> log,
            CancellationToken ct)
        {
            var result = new OperationResult { InstallDir = installDir };
            string targetDir = Path.GetFullPath(installDir);
            string dataDir = Path.Combine(targetDir, "data");
            string gameDir = Path.Combine(targetDir, "game");
            string targetExe = Path.Combine(targetDir, "DLLauncher.exe");
            string tmpExe = targetExe + ".repair.tmp";

            try
            {
                if (IsCriticalSystemPath(targetDir) || ContainsReparsePointInTree(targetDir, null))
                    throw new InvalidOperationException("Операция восстановления отклонена: путь указывает на системный каталог или символическую ссылку.");

                reportProgress(10f, "Проверка установленных компонентов…", 0);
                log("[Repair 1/5] Диагностика установки в: " + targetDir);
                StopRunningLauncher(log);

                string[] requiredDirs = new[]
                {
                    targetDir, dataDir, GetInstallerSubDir(targetDir), Path.Combine(dataDir, "themes"),
                    gameDir, Path.Combine(gameDir, "mods"), Path.Combine(gameDir, "resourcepacks"),
                    Path.Combine(gameDir, "shaderpacks"), Path.Combine(gameDir, "datapacks"), Path.Combine(gameDir, "saves")
                };
                foreach (var d in requiredDirs)
                {
                    if (!Directory.Exists(d))
                    {
                        Directory.CreateDirectory(d);
                        result.RepairedItems++;
                        log("      Восстановлена папка: " + d);
                    }
                }
                ct.ThrowIfCancellationRequested();

                reportProgress(35f, "Проверка контрольной суммы DLLauncher.exe…", 1);
                string expectedSha = ComputeEmbeddedPayloadSha256();
                bool needRestoreExe = !File.Exists(targetExe);
                if (!needRestoreExe)
                {
                    try
                    {
                        var actualSha = ComputeFileSha256(targetExe);
                        if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                        {
                            log("      Обнаружено повреждение или несовпадение SHA-256 файла DLLauncher.exe.");
                            needRestoreExe = true;
                        }
                        else log("      DLLauncher.exe целостен (SHA-256 совпадает).");
                    }
                    catch { needRestoreExe = true; }
                }
                else log("      DLLauncher.exe отсутствует — выполняется восстановление.");

                long exeSize = File.Exists(targetExe) ? new FileInfo(targetExe).Length : 0;
                if (needRestoreExe)
                {
                    reportProgress(55f, "Восстановление DLLauncher.exe…", 2);
                    var asm = Assembly.GetExecutingAssembly();
                    using (var gzRes = asm.GetManifestResourceStream("DLLauncher.exe.gz"))
                    using (var gz = new GZipStream(gzRes, CompressionMode.Decompress))
                    using (var fs = File.Create(tmpExe))
                    {
                        gz.CopyTo(fs);
                        exeSize = fs.Length;
                    }
                    if (!IsValidPe64Executable(tmpExe))
                        throw new InvalidOperationException("Восстановленный DLLauncher.exe не прошёл проверку 64-битного PE заголовка.");
                    var restoredSha = ComputeFileSha256(tmpExe);
                    if (!string.Equals(restoredSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Ошибка проверки SHA-256 при восстановлении DLLauncher.exe.");

                    if (File.Exists(targetExe)) File.Delete(targetExe);
                    File.Move(tmpExe, targetExe);
                    result.RepairedItems++;
                    log("      DLLauncher.exe восстановлен и проверен по SHA-256.");
                }
                ct.ThrowIfCancellationRequested();

                reportProgress(74f, "Проверка конфигурации data\\config.json…", 3);
                string cfgPath = Path.Combine(dataDir, "config.json");
                string bakPath = cfgPath + ".bak";
                if (!IsLikelyValidJsonObject(cfgPath))
                {
                    if (File.Exists(cfgPath))
                    {
                        var quarantine = cfgPath + ".corrupted." + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                        try { File.Copy(cfgPath, quarantine, true); } catch { }
                        log("      Повреждённый config.json перемещён в карантин.");
                    }

                    if (IsLikelyValidJsonObject(bakPath))
                    {
                        File.Copy(bakPath, cfgPath, true);
                        result.RepairedItems++;
                        log("      Конфигурация восстановлена из резервной копии config.json.bak.");
                    }
                    else
                    {
                        var defOpts = new InstallOptions
                        {
                            TargetDir = targetDir, ThemeKey = "Midnight", Language = "Ru",
                            RamPreset = "Balanced", AutoDetectJava = true
                        };
                        if (File.Exists(cfgPath)) File.Delete(cfgPath);
                        WriteOrUpdateConfig(targetDir, dataDir, gameDir, defOpts);
                        result.RepairedItems++;
                        log("      Создана чистая конфигурация config.json (миры и моды сохранены).");
                    }
                }
                else log("      Конфигурация data\\config.json корректна.");

                reportProgress(90f, "Проверка ярлыков и регистрации Windows…", 4);
                var manifestPath = GetManifestPath(targetDir);
                var manifest = InstallManifest.TryLoad(manifestPath) ?? new InstallManifest
                {
                    Version = SetupProgram.VersionText,
                    InstallDir = targetDir,
                    ExeSha256 = expectedSha
                };
                manifest.Version = SetupProgram.VersionText;
                manifest.InstallDir = targetDir;
                manifest.ExeSha256 = expectedSha;

                if (manifest.Shortcuts.Count == 0)
                {
                    string desktopDir = !string.IsNullOrWhiteSpace(shortcutsRootOverride)
                        ? Path.Combine(shortcutsRootOverride, "Desktop")
                        : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    manifest.Shortcuts.Add(Path.Combine(desktopDir, "DL Launcher.lnk"));
                }

                foreach (var lnk in manifest.Shortcuts)
                {
                    if (!File.Exists(lnk))
                    {
                        var dir = Path.GetDirectoryName(lnk);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        if (CreateShortcut(lnk, targetExe, targetDir))
                        {
                            result.RepairedItems++;
                            log("      Восстановлен ярлык: " + lnk);
                        }
                    }
                }

                var uninstallerExe = GetUninstallerPath(targetDir);
                var selfPath = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrWhiteSpace(selfPath) && File.Exists(selfPath) &&
                    !string.Equals(Path.GetFullPath(selfPath), Path.GetFullPath(uninstallerExe), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(selfPath, uninstallerExe, true);
                }

                File.WriteAllText(manifestPath, manifest.ToJson(), new UTF8Encoding(false));

                if (!skipRegistry)
                {
                    if (manifest.FileAssocRegistered) RegisterFileAssociations(targetExe);
                    RegisterUninstaller(targetDir, targetExe, uninstallerExe, exeSize);
                    SetupProgram.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                }

                reportProgress(100f, "Восстановление завершено", 5);
                result.Success = true;
                result.Status = "OK";
                result.InstalledExePath = targetExe;
                result.PreservedUserData = true;
                result.Summary = result.RepairedItems > 0
                    ? string.Format("Восстановлено компонентов: {0}. Все миры, моды и профили сохранены.", result.RepairedItems)
                    : "Все файлы DL Launcher целостны (SHA-256 OK). Исправлений не потребовалось.";
                WriteInstallerSecurityLog(dataDir, "REPAIR", "OK", "RepairedItems=" + result.RepairedItems + " sha256=" + expectedSha);
                log("[DONE] " + result.Summary);
                return result;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch { }
                result.Success = false;
                result.Status = "FAILED";
                result.Summary = ex.Message;
                log("[ERROR] " + ex.Message);
                return result;
            }
        }

        public static OperationResult ExecuteUninstall(
            string installDir,
            bool fullPurgeLauncherData,
            string shortcutsRootOverride,
            bool skipRegistry,
            Action<float, string> reportProgress,
            Action<string> log)
        {
            var result = new OperationResult { InstallDir = installDir };
            string targetDir = Path.GetFullPath(installDir);
            string targetExe = Path.Combine(targetDir, "DLLauncher.exe");
            string dataDir = Path.Combine(targetDir, "data");
            string gameDir = Path.Combine(targetDir, "game");
            string manifestPath = GetManifestPath(targetDir);

            try
            {
                if (IsCriticalSystemPath(targetDir) || IsReparsePoint(targetDir))
                    throw new InvalidOperationException("Удаление остановлено: небезопасный системный путь или точка монтирования (junction/symlink).");

                reportProgress(12f, "Остановка запущенных копий DL Launcher…");
                log("[1/5] Остановка процессов DL Launcher…");
                StopRunningLauncher(log);

                reportProgress(32f, "Удаление ярлыков, созданных установщиком…");
                log("[2/5] Удаление ярлыков…");
                var manifest = InstallManifest.TryLoad(manifestPath);
                var candidateShortcuts = new List<string>();
                if (manifest != null && manifest.Shortcuts.Count > 0)
                {
                    candidateShortcuts.AddRange(manifest.Shortcuts);
                }
                else
                {
                    string desktopDir = !string.IsNullOrWhiteSpace(shortcutsRootOverride)
                        ? Path.Combine(shortcutsRootOverride, "Desktop")
                        : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    string startDir = !string.IsNullOrWhiteSpace(shortcutsRootOverride)
                        ? Path.Combine(shortcutsRootOverride, "StartMenu")
                        : Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    candidateShortcuts.Add(Path.Combine(desktopDir, "DL Launcher.lnk"));
                    candidateShortcuts.Add(Path.Combine(startDir, "DL Launcher.lnk"));
                }

                foreach (var lnk in candidateShortcuts)
                {
                    if (string.IsNullOrWhiteSpace(lnk) || !File.Exists(lnk)) continue;
                    if (manifest == null && !ShortcutPointsTo(lnk, targetExe))
                    {
                        log("      Пропущен сторонний ярлык: " + lnk);
                        continue;
                    }
                    try
                    {
                        File.Delete(lnk);
                        result.RemovedItems.Add("Ярлык: " + Path.GetFileName(lnk));
                        log("      Удалён ярлык: " + lnk);
                    }
                    catch { }
                }

                reportProgress(55f, "Удаление файлов приложения…");
                log("[3/5] Удаление исполняемого файла и временных файлов…");
                string[] appFiles = new[]
                {
                    targetExe,
                    targetExe + ".tmp",
                    targetExe + ".prev.bak",
                    targetExe + ".repair.tmp",
                    Path.Combine(targetDir, "Uninstall-DLLauncher.exe"),
                    Path.Combine(dataDir, "Uninstall-DLLauncher.exe")
                };
                var selfPath = Assembly.GetExecutingAssembly().Location;
                foreach (var f in appFiles)
                {
                    if (File.Exists(f) && IsPathInside(targetDir, f) && !IsReparsePoint(f) &&
                        !string.Equals(Path.GetFullPath(f), Path.GetFullPath(selfPath), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(f);
                        result.RemovedItems.Add(Path.GetFileName(f));
                        log("      Удалён файл: " + f);
                    }
                }

                reportProgress(76f, fullPurgeLauncherData ? "Очистка настроек, кэша и логов лаунчера…" : "Сохранение пользовательских данных…");
                if (fullPurgeLauncherData && Directory.Exists(dataDir) && IsPathInside(targetDir, dataDir) && !IsReparsePoint(dataDir))
                {
                    log("[4/5] Полное удаление данных лаунчера в data\\ (папка game\\ сохраняется)…");
                    string[] launcherDataSubDirs = new[] { "cache", "logs", "themes", "runtimes", "accounts", "skins", "wardrobe", "staging" };
                    foreach (var sub in launcherDataSubDirs)
                    {
                        var subPath = Path.Combine(dataDir, sub);
                        if (Directory.Exists(subPath) && IsPathInside(dataDir, subPath))
                        {
                            if (IsReparsePoint(subPath))
                            {
                                log("      Пропущена символическая ссылка/junction: " + subPath);
                                continue;
                            }
                            try
                            {
                                SafeDeleteDirectoryWithoutReparse(subPath);
                                result.RemovedItems.Add("data\\" + sub + "\\");
                                log("      Удалена папка: " + subPath);
                            }
                            catch { }
                        }
                    }

                    foreach (var file in Directory.GetFiles(dataDir))
                    {
                        if (!IsPathInside(dataDir, file) || IsReparsePoint(file)) continue;
                        if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(selfPath), StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            File.Delete(file);
                            result.RemovedItems.Add("data\\" + Path.GetFileName(file));
                        }
                        catch { }
                    }
                }
                else
                {
                    log("[4/5] Пользовательские настройки в data\\ сохранены.");
                    if (Directory.Exists(dataDir)) result.PreservedItems.Add("Настройки и темы (data\\)");
                }

                if (Directory.Exists(gameDir))
                    result.PreservedItems.Add("Миры, моды и ресурс-паки (game\\)");

                if (File.Exists(manifestPath) && IsPathInside(targetDir, manifestPath))
                    try { File.Delete(manifestPath); } catch { }

                var uninstallerExe = GetUninstallerPath(targetDir);
                if (File.Exists(uninstallerExe) && IsPathInside(targetDir, uninstallerExe))
                {
                    if (!string.Equals(Path.GetFullPath(uninstallerExe), Path.GetFullPath(selfPath), StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(uninstallerExe); } catch { }
                        var instDir = GetInstallerSubDir(targetDir);
                        try { if (Directory.Exists(instDir) && Directory.GetFileSystemEntries(instDir).Length == 0) Directory.Delete(instDir); } catch { }
                    }
                    else ScheduleSelfDelete(uninstallerExe);
                }

                if (fullPurgeLauncherData && Directory.Exists(dataDir))
                    try { if (Directory.GetFileSystemEntries(dataDir).Length == 0) Directory.Delete(dataDir); } catch { }

                reportProgress(92f, "Удаление записей из реестра Windows…");
                log("[5/5] Очистка записей Windows…");
                if (!skipRegistry)
                {
                    try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, false); } catch { }
                    UnregisterFileAssociationsIfOwned(targetExe);
                    SetupProgram.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                    result.RemovedItems.Add("Запись в «Установленные приложения» Windows");
                }

                reportProgress(100f, "Удаление завершено");
                result.Success = true;
                result.Status = "OK";
                result.PreservedUserData = true;
                result.Summary = fullPurgeLauncherData
                    ? "DL Launcher и его настройки/кэш удалены. Ваши игровые миры и моды в game\\ сохранены."
                    : "DL Launcher удалён. Ваши настройки (data\\), миры и моды (game\\) сохранены.";
                if (!fullPurgeLauncherData)
                    WriteInstallerSecurityLog(dataDir, "UNINSTALL", "OK", "Standard uninstall completed (user data preserved).");
                log("[DONE] " + result.Summary);
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Status = "FAILED";
                result.Summary = ex.Message;
                log("[ERROR] " + ex.Message);
                return result;
            }
        }

        private static bool IsLikelyValidJsonObject(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                var txt = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (txt.Length < 10 || !txt.StartsWith("{") || !txt.EndsWith("}")) return false;
                return txt.Contains("\"game\"") || txt.Contains("\"appearance\"") || txt.Contains("\"configVersion\"");
            }
            catch { return false; }
        }

        private static void StopRunningLauncher(Action<string> log)
        {
            foreach (var proc in Process.GetProcessesByName("DLLauncher"))
            {
                try
                {
                    log("      Остановка процесса DLLauncher (PID " + proc.Id + ")…");
                    proc.Kill();
                    proc.WaitForExit(2000);
                }
                catch { }
            }
        }

        private static void TryDeleteOldFile(string candidate, string selfPath)
        {
            if (File.Exists(candidate) && !string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(selfPath), StringComparison.OrdinalIgnoreCase))
                try { File.Delete(candidate); } catch { }
        }

        private static void SafeDeleteDirectoryWithoutReparse(string dir)
        {
            if (IsReparsePoint(dir)) return;
            foreach (var sub in Directory.GetDirectories(dir))
            {
                if (IsReparsePoint(sub))
                {
                    Directory.Delete(sub, false); // remove only the link, never recurse into target!
                }
                else
                {
                    SafeDeleteDirectoryWithoutReparse(sub);
                }
            }
            foreach (var f in Directory.GetFiles(dir))
            {
                if (!IsReparsePoint(f))
                    File.Delete(f);
            }
            if (Directory.GetFileSystemEntries(dir).Length == 0)
                Directory.Delete(dir, false);
        }

        private static void ScheduleSelfDelete(string exePath)
        {
            try
            {
                var dirPath = Path.GetDirectoryName(exePath);
                if (ContainsCmdMetacharacters(exePath) || ContainsCmdMetacharacters(dirPath) || IsReparsePoint(exePath))
                    return;

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"%DL_UNINST_EXE%\" >nul 2>&1 & rmdir \"%DL_UNINST_DIR%\" >nul 2>&1",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                psi.EnvironmentVariables["DL_UNINST_EXE"] = exePath;
                psi.EnvironmentVariables["DL_UNINST_DIR"] = dirPath ?? string.Empty;
                Process.Start(psi);
            }
            catch { }
        }

        private static bool CreateShortcut(string path, string target, string workDir)
        {
            try
            {
                var st = Type.GetTypeFromProgID("WScript.Shell");
                if (st == null) return false;
                dynamic sh = Activator.CreateInstance(st);
                dynamic lnk = sh.CreateShortcut(path);
                lnk.TargetPath = target;
                lnk.WorkingDirectory = workDir;
                lnk.IconLocation = target + ",0";
                lnk.Description = "DL Launcher v" + SetupProgram.VersionText;
                lnk.Save();
                return File.Exists(path);
            }
            catch { return false; }
        }

        private static bool ShortcutPointsTo(string lnkPath, string expectedExe)
        {
            try
            {
                var st = Type.GetTypeFromProgID("WScript.Shell");
                if (st == null) return false;
                dynamic sh = Activator.CreateInstance(st);
                dynamic lnk = sh.CreateShortcut(lnkPath);
                string target = lnk.TargetPath as string;
                return !string.IsNullOrWhiteSpace(target) &&
                       string.Equals(Path.GetFullPath(target), Path.GetFullPath(expectedExe), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void RegisterFileAssociations(string exePath)
        {
            try
            {
                foreach (var ext in new[] { ".dlpack", ".mrpack" })
                    using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext))
                        if (k != null) k.SetValue("", "DLLauncher.Modpack");
                using (var desc = Registry.CurrentUser.CreateSubKey(@"Software\Classes\DLLauncher.Modpack"))
                    if (desc != null) desc.SetValue("", "DL Launcher Modpack");
                using (var icon = Registry.CurrentUser.CreateSubKey(@"Software\Classes\DLLauncher.Modpack\DefaultIcon"))
                    if (icon != null) icon.SetValue("", "\"" + exePath + "\",0");
                using (var cmd = Registry.CurrentUser.CreateSubKey(@"Software\Classes\DLLauncher.Modpack\shell\open\command"))
                    if (cmd != null) cmd.SetValue("", "\"" + exePath + "\" \"%1\"");
            }
            catch { }
        }

        private static void UnregisterFileAssociationsIfOwned(string exePath)
        {
            try
            {
                using (var cmd = Registry.CurrentUser.OpenSubKey(@"Software\Classes\DLLauncher.Modpack\shell\open\command"))
                {
                    var val = cmd != null ? cmd.GetValue("") as string : null;
                    if (!string.IsNullOrWhiteSpace(val) && val.IndexOf(exePath, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\DLLauncher.Modpack", false);
                        foreach (var ext in new[] { ".dlpack", ".mrpack" })
                        {
                            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext))
                                if (k != null && string.Equals(k.GetValue("") as string, "DLLauncher.Modpack", StringComparison.OrdinalIgnoreCase))
                                    Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ext, false);
                        }
                    }
                }
            }
            catch { }
        }

        private static void RegisterUninstaller(string targetDir, string targetExe, string uninstallExe, long exeSizeBytes)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath))
                {
                    if (key == null) return;
                    key.SetValue("DisplayName", "DL Launcher");
                    key.SetValue("DisplayVersion", SetupProgram.VersionText);
                    key.SetValue("Publisher", "dimaladno");
                    key.SetValue("URLInfoAbout", SetupProgram.WebsiteUrl);
                    key.SetValue("InstallLocation", targetDir);
                    key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                    key.SetValue("DisplayIcon", targetExe + ",0");
                    key.SetValue("EstimatedSize", (int)Math.Max(24000L, exeSizeBytes / 1024L), RegistryValueKind.DWord);
                    key.SetValue("UninstallString", "\"" + uninstallExe + "\" --uninstall");
                    key.SetValue("ModifyPath", "\"" + uninstallExe + "\" --maintenance");
                    key.SetValue("NoModify", 0, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }
}