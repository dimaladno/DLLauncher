using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace DLLauncher.Setup
{
    internal static partial class InstallerEngine
    {
        public const string DefaultInstallDir = @"C:\Games\DLLauncher";
        private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DLLauncher";

        private static readonly string[] LegacyGameDirs = new[]
        {
            ".fabric", "assets", "CustomSkinLoader", "dl-installers", "downloads",
            "libraries", "logs", "meteor-client", "mods", "resourcepacks",
            "saves", "screenshots", "shaderpacks", "versions", "config", "crash-reports"
        };

        private static readonly string[] LegacyGameFiles = new[]
        {
            "authlib-injector.log", "command_history.txt", "options.txt", "optionsof.txt",
            "optionsshaders.txt", "servers.dat", "servers.dat_old", "usercache.json", "usernamecache.json"
        };

        public static string GetInstallerSubDir(string installDir) { return Path.Combine(installDir, "data", "installer"); }
        public static string GetUninstallerPath(string installDir) { return Path.Combine(GetInstallerSubDir(installDir), "DL-Launcher-Uninstall.exe"); }
        public static string GetManifestPath(string installDir) { return Path.Combine(GetInstallerSubDir(installDir), "install-manifest.json"); }

        public static ExistingInstallInfo DetectExisting(string preferredDir, bool skipRegistry)
        {
            var info = new ExistingInstallInfo();
            string regDir = null;
            string regVer = null;

            if (!skipRegistry)
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(UninstallRegPath))
                    {
                        if (key != null)
                        {
                            regDir = key.GetValue("InstallLocation") as string;
                            regVer = key.GetValue("DisplayVersion") as string;
                        }
                    }
                }
                catch { }
            }

            string candidateDir = !string.IsNullOrWhiteSpace(preferredDir)
                ? preferredDir
                : (!string.IsNullOrWhiteSpace(regDir) ? regDir : DefaultInstallDir);

            string exePath = Path.Combine(candidateDir, "DLLauncher.exe");
            if (!File.Exists(exePath) && !string.IsNullOrWhiteSpace(regDir) &&
                !string.Equals(candidateDir, regDir, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(regDir, "DLLauncher.exe")))
            {
                candidateDir = regDir;
                exePath = Path.Combine(candidateDir, "DLLauncher.exe");
            }

            string cfgPath = Path.Combine(candidateDir, "data", "config.json");
            string manifestPath = GetManifestPath(candidateDir);

            info.InstallDir = candidateDir;
            info.ManifestPath = manifestPath;
            info.HasConfig = File.Exists(cfgPath);
            info.IsInstalled = File.Exists(exePath) || File.Exists(manifestPath);

            if (info.IsInstalled)
            {
                string ver = null;
                if (File.Exists(exePath))
                {
                    try
                    {
                        var fvi = FileVersionInfo.GetVersionInfo(exePath);
                        if (!string.IsNullOrWhiteSpace(fvi.ProductVersion)) ver = CleanVersion(fvi.ProductVersion);
                        else if (!string.IsNullOrWhiteSpace(fvi.FileVersion)) ver = CleanVersion(fvi.FileVersion);
                    }
                    catch { }
                }
                if (string.IsNullOrWhiteSpace(ver))
                {
                    var m = InstallManifest.TryLoad(manifestPath);
                    if (m != null && !string.IsNullOrWhiteSpace(m.Version)) ver = m.Version;
                }
                if (string.IsNullOrWhiteSpace(ver) && !string.IsNullOrWhiteSpace(regVer))
                    ver = regVer;

                info.InstalledVersion = string.IsNullOrWhiteSpace(ver) ? "неизвестна" : ver;
            }

            try
            {
                var savesDir = Path.Combine(candidateDir, "game", "saves");
                if (Directory.Exists(savesDir)) info.SavesCount = Directory.GetDirectories(savesDir).Length;
                var modsDir = Path.Combine(candidateDir, "game", "mods");
                if (Directory.Exists(modsDir)) info.ModsCount = Directory.GetFiles(modsDir, "*.jar*").Length;
            }
            catch { }

            return info;
        }

        private static string CleanVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var m = Regex.Match(raw, @"(\d+\.\d+\.\d+)");
            return m.Success ? m.Groups[1].Value : raw.Trim();
        }

        public static SystemCheckResult CheckSystemRequirements(string targetDir, long minFreeBytes, bool skipRegistry)
        {
            var r = new SystemCheckResult();
            r.Is64BitOs = Environment.Is64BitOperatingSystem;
            var osVer = Environment.OSVersion.Version;
            int buildNum = osVer.Build;
            try
            {
                using (var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (cv != null)
                    {
                        var cb = cv.GetValue("CurrentBuildNumber") as string;
                        int parsed;
                        if (!string.IsNullOrWhiteSpace(cb) && int.TryParse(cb, out parsed) && parsed > buildNum)
                            buildNum = parsed;
                    }
                }
            }
            catch { }
            r.IsSupportedWindows = buildNum >= 10240 || osVer.Major >= 10;
            string winLabel = buildNum >= 22000 ? "11" : (buildNum >= 10240 ? "10" : (osVer.Major + "." + osVer.Minor));
            r.OsSummary = string.Format("Windows {0} (build {1}) · {2}", winLabel, buildNum, r.Is64BitOs ? "64-bit (x64)" : "32-bit");

            if (!r.Is64BitOs) { r.ErrorMessage = "Требуется 64-разрядная версия Windows (x64)."; return r; }
            if (string.IsNullOrWhiteSpace(targetDir)) { r.ErrorMessage = "Укажите папку установки."; return r; }

            string fullPath;
            try
            {
                if (!Path.IsPathRooted(targetDir) || targetDir.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                {
                    r.ErrorMessage = "Указан некорректный путь установки.";
                    return r;
                }
                fullPath = Path.GetFullPath(targetDir);
                r.IsPathValid = true;
            }
            catch { r.ErrorMessage = "Указан некорректный путь установки."; return r; }

            try
            {
                var root = Path.GetPathRoot(fullPath);
                if (!string.IsNullOrEmpty(root))
                {
                    var di = new DriveInfo(root);
                    if (!di.IsReady) { r.ErrorMessage = "Диск " + root + " недоступен."; return r; }
                    r.FreeBytes = di.AvailableFreeSpace;
                    r.HasEnoughSpace = r.FreeBytes >= minFreeBytes;
                    double freeGb = r.FreeBytes / (1024.0 * 1024.0 * 1024.0);
                    double reqMb = minFreeBytes / (1024.0 * 1024.0);
                    r.DiskSummary = freeGb >= 1.0
                        ? string.Format("Свободно на {0} {1:F1} ГБ (требуется {2:F0} МБ)", root.TrimEnd('\\'), freeGb, reqMb)
                        : string.Format("Свободно на {0} {1:F0} МБ (требуется {2:F0} МБ)", root.TrimEnd('\\'), r.FreeBytes / (1024.0 * 1024.0), reqMb);
                    if (!r.HasEnoughSpace)
                        r.ErrorMessage = string.Format("Недостаточно свободного места на диске {0}: доступно {1:F0} МБ, требуется {2:F0} МБ.",
                            root.TrimEnd('\\'), r.FreeBytes / (1024.0 * 1024.0), reqMb);
                }
            }
            catch { r.HasEnoughSpace = false; r.ErrorMessage = "Не удалось проверить свободное место на выбранном диске."; }

            r.IsWritable = CanWriteToDirectoryNonDestructive(fullPath);
            if (!r.IsWritable && string.IsNullOrEmpty(r.ErrorMessage))
                r.ErrorMessage = "Нет прав записи в выбранную папку. Выберите другую папку (например C:\\Games\\DLLauncher).";

            var existing = DetectExisting(fullPath, skipRegistry);
            if (existing.IsInstalled && string.Equals(Path.GetFullPath(existing.InstallDir).TrimEnd('\\'), fullPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                r.HasExistingInstall = true;
                r.ExistingVersion = existing.InstalledVersion;
            }
            return r;
        }

        public static bool CanWriteToDirectoryNonDestructive(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
                string full = Path.GetFullPath(path);
                string probeDir = full;
                while (!Directory.Exists(probeDir))
                {
                    var parent = Path.GetDirectoryName(probeDir);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, probeDir, StringComparison.OrdinalIgnoreCase))
                        return false;
                    probeDir = parent;
                }
                var testFile = Path.Combine(probeDir, ".dl_write_probe_" + Guid.NewGuid().ToString("N"));
                using (var fs = File.Create(testFile)) fs.WriteByte(0x4F);
                File.Delete(testFile);
                return true;
            }
            catch { return false; }
        }

        public static string ComputeEmbeddedPayloadSha256()
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var gzRes = asm.GetManifestResourceStream("DLLauncher.exe.gz"))
            {
                if (gzRes == null) throw new InvalidOperationException("Встроенный пакет DLLauncher.exe.gz не найден.");
                using (var gz = new GZipStream(gzRes, CompressionMode.Decompress))
                using (var sha = SHA256.Create())
                    return BytesToHex(sha.ComputeHash(gz));
            }
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
                return BytesToHex(sha.ComputeHash(fs));
        }

        private static string BytesToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        private static bool IsPathInside(string rootDir, string candidatePath)
        {
            string normRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string normCand = Path.GetFullPath(candidatePath);
            return normCand.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase);
        }
    }
}