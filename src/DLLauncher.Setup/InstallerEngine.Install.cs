using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DLLauncher.Setup
{
    internal static partial class InstallerEngine
    {
        public static OperationResult ExecuteInstallOrUpgrade(
            InstallOptions opts,
            Action<float, string, int> reportProgress,
            Action<string> log,
            CancellationToken ct)
        {
            var result = new OperationResult { InstallDir = opts.TargetDir };
            string targetDir = Path.GetFullPath(opts.TargetDir);
            string dataDir = Path.Combine(targetDir, "data");
            string gameDir = Path.Combine(targetDir, "game");
            string targetExe = Path.Combine(targetDir, "DLLauncher.exe");
            string tmpExe = targetExe + ".tmp";
            string bakExe = targetExe + ".prev.bak";
            bool targetExistedBefore = Directory.Exists(targetDir);
            bool exeExistedBefore = File.Exists(targetExe);

            try
            {
                reportProgress(4f, "Проверка системных требований и прав доступа…", 0);
                log("[1/5] Проверка системы и целевой папки: " + targetDir);
                var check = CheckSystemRequirements(targetDir, opts.MinFreeBytes, opts.SkipRegistry);
                if (!check.Is64BitOs || !check.IsPathValid || !check.HasEnoughSpace || !check.IsWritable)
                {
                    result.Status = "FAILED";
                    result.Summary = check.ErrorMessage ?? "Ошибка проверки системных требований.";
                    log("[ERROR] " + result.Summary);
                    return result;
                }
                log("      " + check.OsSummary + " · " + check.DiskSummary);
                ct.ThrowIfCancellationRequested();

                StopRunningLauncher(log);

                reportProgress(14f, "Подготовка структуры каталогов (data/ и game/)…", 1);
                log("[2/5] Создание структуры каталогов (DLLauncher.exe, data/, game/)…");
                Directory.CreateDirectory(targetDir);
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(GetInstallerSubDir(targetDir));
                Directory.CreateDirectory(Path.Combine(dataDir, "themes"));
                Directory.CreateDirectory(gameDir);
                Directory.CreateDirectory(Path.Combine(gameDir, "mods"));
                Directory.CreateDirectory(Path.Combine(gameDir, "resourcepacks"));
                Directory.CreateDirectory(Path.Combine(gameDir, "shaderpacks"));
                Directory.CreateDirectory(Path.Combine(gameDir, "datapacks"));
                Directory.CreateDirectory(Path.Combine(gameDir, "saves"));

                int migrated = MigrateLegacyRootFilesToGameDir(targetDir, gameDir);
                if (migrated > 0) log("      Перенесено устаревших элементов в game/: " + migrated);

                var selfPath = Assembly.GetExecutingAssembly().Location;
                TryDeleteOldFile(Path.Combine(targetDir, "Uninstall-DLLauncher.exe"), selfPath);
                TryDeleteOldFile(Path.Combine(dataDir, "Uninstall-DLLauncher.exe"), selfPath);
                ct.ThrowIfCancellationRequested();

                reportProgress(20f, "Распаковка DL Launcher v" + SetupProgram.VersionText + "…", 2);
                log("[3/5] Распаковка встроенного пакета DLLauncher.exe.gz во временный файл…");

                var sw = Stopwatch.StartNew();
                long bytesWritten = 0;
                string actualSha256;

                var asm = Assembly.GetExecutingAssembly();
                using (var gzRes = asm.GetManifestResourceStream("DLLauncher.exe.gz"))
                {
                    if (gzRes == null)
                        throw new InvalidOperationException("Встроенный пакет DLLauncher.exe.gz не найден в ресурсах установщика.");

                    long compressedLen = gzRes.CanSeek ? gzRes.Length : 18L * 1024L * 1024L;
                    if (File.Exists(tmpExe)) File.Delete(tmpExe);

                    using (var gz = new GZipStream(gzRes, CompressionMode.Decompress))
                    using (var fs = new FileStream(tmpExe, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                    using (var sha = SHA256.Create())
                    {
                        var buffer = new byte[65536];
                        int read;
                        long lastReported = 0;
                        while ((read = gz.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            fs.Write(buffer, 0, read);
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            bytesWritten += read;

                            if (bytesWritten - lastReported >= 512 * 1024)
                            {
                                lastReported = bytesWritten;
                                float ratio = gzRes.CanSeek && compressedLen > 0
                                    ? Math.Min(1f, (float)gzRes.Position / (float)compressedLen)
                                    : Math.Min(0.95f, bytesWritten / (25f * 1024f * 1024f));
                                reportProgress(20f + ratio * 50f, string.Format("Распаковка DL Launcher ({0:F1} МБ)…", bytesWritten / (1024.0 * 1024.0)), 2);
                            }
                        }
                        sha.TransformFinalBlock(new byte[0], 0, 0);
                        actualSha256 = BytesToHex(sha.Hash);
                    }
                }
                sw.Stop();

                reportProgress(74f, "Проверка целостности SHA-256…", 2);
                if (bytesWritten < 1024 * 1024)
                    throw new InvalidOperationException("Распакованный файл DLLauncher.exe повреждён (размер меньше 1 МБ).");
                if (!IsValidPe64Executable(tmpExe))
                    throw new InvalidOperationException("Распакованный файл не прошёл проверку 64-битного заголовка PE.");

                string expectedSha256 = ComputeEmbeddedPayloadSha256();
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Контрольная сумма SHA-256 распакованного файла не совпала.");

                double speedMb = sw.Elapsed.TotalSeconds > 0.01 ? (bytesWritten / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds : 99.0;
                log(string.Format("      Распаковано {0:F1} МБ ({1:F0} МБ/с) · SHA-256: {2}… OK", bytesWritten / (1024.0 * 1024.0), speedMb, actualSha256.Substring(0, 12)));
                ct.ThrowIfCancellationRequested();

                if (exeExistedBefore)
                {
                    File.Copy(targetExe, bakExe, true);
                    log("      Создана резервная копия предыдущей версии DLLauncher.exe.prev.bak");
                }
                if (File.Exists(targetExe)) File.Delete(targetExe);
                File.Move(tmpExe, targetExe);
                if (File.Exists(bakExe)) { try { File.Delete(bakExe); } catch { } }

                reportProgress(82f, "Настройка конфигурации и сохранение данных…", 3);
                log("[4/5] Конфигурация и сохранение пользовательских данных…");

                if (opts.SmartImport && !string.IsNullOrWhiteSpace(opts.SmartImportSourcePath) && Directory.Exists(opts.SmartImportSourcePath))
                {
                    result.ImportedFiles = CopyFolderIfPresent(opts.SmartImportSourcePath, gameDir, ct);
                    log("      Перенесено пользовательских файлов: " + result.ImportedFiles);
                }

                result.PreservedUserData = WriteOrUpdateConfig(targetDir, dataDir, gameDir, opts);
                WriteInstallerSecurityLog(dataDir, "INSTALL", "OK", "Installed DLLauncher v" + SetupProgram.VersionText + " sha256=" + actualSha256);
                log(result.PreservedUserData
                    ? "      Существующий data\\config.json сохранён (аккаунты, профили и миры не тронуты)."
                    : "      Создан новый data\\config.json (тема: " + opts.ThemeKey + ").");

                var uninstallerExe = GetUninstallerPath(targetDir);
                if (!string.IsNullOrWhiteSpace(selfPath) && File.Exists(selfPath) &&
                    !string.Equals(Path.GetFullPath(selfPath), Path.GetFullPath(uninstallerExe), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(selfPath, uninstallerExe, true);
                }
                ct.ThrowIfCancellationRequested();

                reportProgress(92f, "Создание ярлыков и регистрация в Windows…", 4);
                log("[5/5] Интеграция с Windows и запись манифеста…");

                var manifest = new InstallManifest
                {
                    Version = SetupProgram.VersionText,
                    InstallDir = targetDir,
                    ExeSha256 = actualSha256,
                    FileAssocRegistered = opts.RegisterFileAssociations && !opts.SkipRegistry
                };

                string desktopDir = !string.IsNullOrWhiteSpace(opts.ShortcutsRootOverride)
                    ? Path.Combine(opts.ShortcutsRootOverride, "Desktop")
                    : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string startDir = !string.IsNullOrWhiteSpace(opts.ShortcutsRootOverride)
                    ? Path.Combine(opts.ShortcutsRootOverride, "StartMenu")
                    : Environment.GetFolderPath(Environment.SpecialFolder.Programs);

                if (opts.CreateDesktopShortcut)
                {
                    Directory.CreateDirectory(desktopDir);
                    string lnk = Path.Combine(desktopDir, "DL Launcher.lnk");
                    if (CreateShortcut(lnk, targetExe, targetDir))
                    {
                        manifest.Shortcuts.Add(lnk);
                        log("      Ярлык на рабочем столе: " + lnk);
                    }
                }

                if (opts.CreateStartMenuShortcut)
                {
                    Directory.CreateDirectory(startDir);
                    string lnk = Path.Combine(startDir, "DL Launcher.lnk");
                    if (CreateShortcut(lnk, targetExe, targetDir))
                    {
                        manifest.Shortcuts.Add(lnk);
                        log("      Ярлык в меню «Пуск»: " + lnk);
                    }
                }

                File.WriteAllText(GetManifestPath(targetDir), manifest.ToJson(), new UTF8Encoding(false));

                if (!opts.SkipRegistry)
                {
                    if (opts.RegisterFileAssociations)
                    {
                        RegisterFileAssociations(targetExe);
                        log("      Зарегистрированы ассоциации .dlpack и .mrpack.");
                    }
                    RegisterUninstaller(targetDir, targetExe, uninstallerExe, bytesWritten);
                    SetupProgram.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                    log("      Запись программы добавлена в «Установленные приложения» Windows.");
                }

                reportProgress(100f, "Установка успешно завершена", 5);
                result.Success = true;
                result.Status = "OK";
                result.InstalledExePath = targetExe;
                result.Summary = result.PreservedUserData
                    ? string.Format("Обновлено до DL Launcher v{0} · настройки, миры и моды сохранены", SetupProgram.VersionText)
                    : string.Format("Установлено DL Launcher v{0} · SHA-256 проверен", SetupProgram.VersionText);
                log("[DONE] " + result.Summary);
                return result;
            }
            catch (OperationCanceledException)
            {
                log("[CANCEL] Установка отменена пользователем. Выполняется безопасный откат…");
                RollbackFailedInstall(targetDir, targetExe, tmpExe, bakExe, targetExistedBefore, exeExistedBefore, log);
                result.Success = false;
                result.Cancelled = true;
                result.Status = "CANCELLED";
                result.Summary = "Установка отменена. Временные файлы очищены, предыдущая версия не пострадала.";
                return result;
            }
            catch (Exception ex)
            {
                log("[ERROR] " + ex.Message + " — выполняется откат…");
                RollbackFailedInstall(targetDir, targetExe, tmpExe, bakExe, targetExistedBefore, exeExistedBefore, log);
                result.Success = false;
                result.Status = "FAILED";
                result.Summary = ex.Message;
                return result;
            }
        }

        private static void RollbackFailedInstall(
            string targetDir, string targetExe, string tmpExe, string bakExe,
            bool targetExistedBefore, bool exeExistedBefore, Action<string> log)
        {
            try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch { }
            if (exeExistedBefore && File.Exists(bakExe))
            {
                try
                {
                    if (File.Exists(targetExe)) File.Delete(targetExe);
                    File.Move(bakExe, targetExe);
                    log("      Предыдущий DLLauncher.exe восстановлен из резервной копии.");
                }
                catch { }
            }
            else if (!exeExistedBefore && File.Exists(targetExe))
            {
                try { File.Delete(targetExe); } catch { }
            }

            if (!targetExistedBefore && Directory.Exists(targetDir))
            {
                try
                {
                    RemoveEmptySubDirs(targetDir);
                    if (Directory.GetFileSystemEntries(targetDir).Length == 0)
                        Directory.Delete(targetDir, false);
                }
                catch { }
            }
        }

        private static void RemoveEmptySubDirs(string dir)
        {
            foreach (var sub in Directory.GetDirectories(dir))
            {
                RemoveEmptySubDirs(sub);
                try
                {
                    if (Directory.GetFileSystemEntries(sub).Length == 0)
                        Directory.Delete(sub, false);
                }
                catch { }
            }
        }

        private static int MigrateLegacyRootFilesToGameDir(string targetDir, string gameDir)
        {
            int moved = 0;
            foreach (var dirName in LegacyGameDirs)
            {
                var src = Path.Combine(targetDir, dirName);
                var dst = Path.Combine(gameDir, dirName);
                if (!Directory.Exists(src)) continue;
                try
                {
                    if (!Directory.Exists(dst)) { Directory.Move(src, dst); moved++; }
                    else { MergeDirectoryContents(src, dst); try { Directory.Delete(src, true); } catch { } moved++; }
                }
                catch { }
            }
            foreach (var fileName in LegacyGameFiles)
            {
                var src = Path.Combine(targetDir, fileName);
                var dst = Path.Combine(gameDir, fileName);
                if (!File.Exists(src)) continue;
                try
                {
                    if (!File.Exists(dst)) File.Move(src, dst);
                    else { File.Copy(src, dst, true); File.Delete(src); }
                    moved++;
                }
                catch { }
            }
            return moved;
        }

        private static void MergeDirectoryContents(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.GetFiles(srcDir))
            {
                var target = Path.Combine(dstDir, Path.GetFileName(file));
                if (!File.Exists(target)) File.Move(file, target);
            }
            foreach (var sub in Directory.GetDirectories(srcDir))
            {
                var target = Path.Combine(dstDir, Path.GetFileName(sub));
                if (!Directory.Exists(target)) Directory.Move(sub, target);
                else MergeDirectoryContents(sub, target);
            }
        }

        private static bool WriteOrUpdateConfig(string targetDir, string dataDir, string gameDir, InstallOptions opts)
        {
            Directory.CreateDirectory(dataDir);
            var cfgPath = Path.Combine(dataDir, "config.json");
            var escapedGameDir = gameDir.Replace("\\", "\\\\").Replace("\"", "\\\"");

            if (File.Exists(cfgPath) && IsLikelyValidJsonObject(cfgPath))
            {
                try
                {
                    var existing = File.ReadAllText(cfgPath, Encoding.UTF8);
                    var escapedOldRoot = Regex.Escape(targetDir.Replace("\\", "\\\\"));
                    var updated = Regex.Replace(
                        existing,
                        "(\"gameDirectory\"\\s*:\\s*\")" + escapedOldRoot + "(\")",
                        "$1" + escapedGameDir.Replace("$", "$$") + "$2",
                        RegexOptions.IgnoreCase);
                    if (!string.Equals(existing, updated, StringComparison.Ordinal))
                        File.WriteAllText(cfgPath, updated, new UTF8Encoding(false));
                }
                catch { }
                return true;
            }

            int ramMb = opts.RamPreset == "Low" ? 2048 : (opts.RamPreset == "Max" ? 6144 : 4096);
            bool lowEnd = opts.RamPreset == "Low";

            var json =
                "{\r\n" +
                "  \"configVersion\": 3,\r\n" +
                "  \"game\": {\r\n" +
                "    \"gameDirectory\": \"" + escapedGameDir + "\",\r\n" +
                "    \"maxRamMb\": " + ramMb + ",\r\n" +
                "    \"autoDetectJava\": " + (opts.AutoDetectJava ? "true" : "false") + "\r\n" +
                "  },\r\n" +
                "  \"appearance\": {\r\n" +
                "    \"theme\": \"" + (opts.ThemeKey ?? "Midnight") + "\",\r\n" +
                "    \"language\": \"" + (opts.Language ?? "Ru") + "\",\r\n" +
                "    \"cardOpacity\": 0.96,\r\n" +
                "    \"lowGpuMode\": " + (lowEnd ? "true" : "false") + ",\r\n" +
                "    \"animationsEnabled\": " + (lowEnd ? "false" : "true") + ",\r\n" +
                "    \"blurEnabled\": " + (lowEnd ? "false" : "true") + ",\r\n" +
                "    \"hasAppliedHardwarePreset\": true\r\n" +
                "  },\r\n" +
                "  \"launcher\": {\r\n" +
                "    \"minimizeToTray\": false,\r\n" +
                "    \"hasCompletedOnboarding\": true\r\n" +
                "  }\r\n" +
                "}\r\n";

            File.WriteAllText(cfgPath, json, new UTF8Encoding(false));
            return false;
        }

        private static int CopyFolderIfPresent(string srcRoot, string dstGameRoot, CancellationToken ct)
        {
            int count = 0;
            foreach (var sub in new[] { "mods", "resourcepacks", "shaderpacks", "saves" })
            {
                var src = Path.Combine(srcRoot, sub);
                if (!Directory.Exists(src)) continue;
                var dst = Path.Combine(dstGameRoot, sub);
                foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = file.Substring(src.Length).TrimStart('\\', '/');
                    var target = Path.Combine(dst, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if (!File.Exists(target)) { File.Copy(file, target, false); count++; }
                }
            }
            return count;
        }
    }
}