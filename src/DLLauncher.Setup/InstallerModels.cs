using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DLLauncher.Setup
{
    internal sealed class CliArgs
    {
        public bool ForceUninstall;
        public bool ForceRepair;
        public bool ForceMaintenance;
        public bool ForceFresh;
        public bool SilentInstall;
        public bool SilentRepair;
        public bool SilentUninstall;
        public bool DesktopShortcut = true;
        public bool StartMenuShortcut = true;
        public bool FileAssoc = true;
        public bool PurgeData;
        public bool SkipRegistry;
        public int SimulateCancelStage;
        public long MinFreeBytes = SetupProgram.DefaultMinFreeBytes;
        public string TargetDir;
        public string ShortcutsRootOverride;
        public string CaptureScreen;
        public string CaptureOutputPath;

        public bool HasSilentAction { get { return SilentInstall || SilentRepair || SilentUninstall; } }

        public static CliArgs Parse(string[] args)
        {
            var c = new CliArgs();
            if (args == null) return c;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? string.Empty;
                if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)) c.ForceUninstall = true;
                else if (string.Equals(a, "--repair", StringComparison.OrdinalIgnoreCase)) c.ForceRepair = true;
                else if (string.Equals(a, "--maintenance", StringComparison.OrdinalIgnoreCase)) c.ForceMaintenance = true;
                else if (string.Equals(a, "--fresh", StringComparison.OrdinalIgnoreCase)) c.ForceFresh = true;
                else if (string.Equals(a, "--silent-install", StringComparison.OrdinalIgnoreCase)) c.SilentInstall = true;
                else if (string.Equals(a, "--silent-repair", StringComparison.OrdinalIgnoreCase)) c.SilentRepair = true;
                else if (string.Equals(a, "--silent-uninstall", StringComparison.OrdinalIgnoreCase)) c.SilentUninstall = true;
                else if (string.Equals(a, "--skip-registry", StringComparison.OrdinalIgnoreCase)) c.SkipRegistry = true;
                else if (string.Equals(a, "--purge-data", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && (args[i + 1] == "0" || args[i + 1] == "1"))
                        c.PurgeData = args[++i] == "1";
                    else
                        c.PurgeData = true;
                }
                else if (string.Equals(a, "--dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    c.TargetDir = args[++i];
                else if (string.Equals(a, "--shortcuts-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    c.ShortcutsRootOverride = args[++i];
                else if (string.Equals(a, "--desktop-shortcut", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    c.DesktopShortcut = args[++i] != "0";
                else if (string.Equals(a, "--startmenu-shortcut", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    c.StartMenuShortcut = args[++i] != "0";
                else if (string.Equals(a, "--file-assoc", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    c.FileAssoc = args[++i] != "0";
                else if (string.Equals(a, "--min-free-mb", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    long mb;
                    if (long.TryParse(args[++i], out mb) && mb > 0)
                        c.MinFreeBytes = mb * 1024L * 1024L;
                }
                else if (string.Equals(a, "--simulate-cancel-stage", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int st;
                    if (int.TryParse(args[++i], out st)) c.SimulateCancelStage = st;
                }
                else if (string.Equals(a, "--capture-screen", StringComparison.OrdinalIgnoreCase) && i + 2 < args.Length)
                {
                    c.CaptureScreen = args[++i];
                    c.CaptureOutputPath = args[++i];
                }
            }
            return c;
        }
    }

    internal sealed class InstallOptions
    {
        public string TargetDir;
        public string ThemeKey;
        public string Language;
        public string RamPreset;
        public bool AutoDetectJava;
        public bool CreateDesktopShortcut;
        public bool CreateStartMenuShortcut;
        public bool RegisterFileAssociations;
        public bool LaunchAfterInstall;
        public bool SmartImport;
        public string SmartImportSourcePath;
        public long MinFreeBytes = SetupProgram.DefaultMinFreeBytes;
        public string ShortcutsRootOverride;
        public bool SkipRegistry;
        public int SimulateCancelAtStage;
    }

    internal sealed class SystemCheckResult
    {
        public bool Is64BitOs;
        public bool IsSupportedWindows;
        public string OsSummary;
        public bool IsPathValid;
        public bool HasEnoughSpace;
        public long FreeBytes;
        public bool IsWritable;
        public bool HasExistingInstall;
        public string ExistingVersion;
        public string ErrorMessage;
        public string DiskSummary;
    }

    internal sealed class ExistingInstallInfo
    {
        public bool IsInstalled;
        public string InstallDir;
        public string InstalledVersion;
        public bool HasConfig;
        public int SavesCount;
        public int ModsCount;
        public string ManifestPath;
    }

    internal sealed class OperationResult
    {
        public bool Success;
        public bool Cancelled;
        public string Status;
        public string Summary;
        public string InstalledExePath;
        public string InstallDir;
        public bool PreservedUserData;
        public int ImportedFiles;
        public int RepairedItems;
        public List<string> RemovedItems = new List<string>();
        public List<string> PreservedItems = new List<string>();
    }

    internal sealed class DetectedLauncherSource
    {
        public string Name;
        public string BasePath;
        public int ModsCount;
        public int SavesCount;
    }

    internal sealed class InstallManifest
    {
        public string Version = SetupProgram.VersionText;
        public string InstallDir = string.Empty;
        public string ExeSha256 = string.Empty;
        public List<string> Shortcuts = new List<string>();
        public bool FileAssocRegistered;

        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\r\n");
            sb.AppendFormat("  \"version\": \"{0}\",\r\n", Escape(Version));
            sb.AppendFormat("  \"installDir\": \"{0}\",\r\n", Escape(InstallDir));
            sb.AppendFormat("  \"exeSha256\": \"{0}\",\r\n", Escape(ExeSha256));
            sb.AppendFormat("  \"fileAssocRegistered\": {0},\r\n", FileAssocRegistered ? "true" : "false");
            sb.Append("  \"shortcuts\": [");
            for (int i = 0; i < Shortcuts.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.AppendFormat("\"{0}\"", Escape(Shortcuts[i]));
            }
            sb.Append("]\r\n}\r\n");
            return sb.ToString();
        }

        public static InstallManifest TryLoad(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                var txt = File.ReadAllText(path, Encoding.UTF8);
                var m = new InstallManifest();
                m.Version = MatchString(txt, "version") ?? string.Empty;
                m.InstallDir = MatchString(txt, "installDir") ?? string.Empty;
                m.ExeSha256 = MatchString(txt, "exeSha256") ?? string.Empty;
                m.FileAssocRegistered = Regex.IsMatch(txt, "\"fileAssocRegistered\"\\s*:\\s*true", RegexOptions.IgnoreCase);

                var arrMatch = Regex.Match(txt, "\"shortcuts\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
                if (arrMatch.Success)
                {
                    var items = Regex.Matches(arrMatch.Groups[1].Value, "\"((?:\\\\.|[^\"\\\\])*)\"");
                    foreach (Match im in items)
                        m.Shortcuts.Add(Unescape(im.Groups[1].Value));
                }
                return m;
            }
            catch { return null; }
        }

        private static string MatchString(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            return m.Success ? Unescape(m.Groups[1].Value) : null;
        }

        private static string Escape(string s) { return string.IsNullOrEmpty(s) ? string.Empty : s.Replace("\\", "\\\\").Replace("\"", "\\\""); }
        private static string Unescape(string s) { return string.IsNullOrEmpty(s) ? string.Empty : s.Replace("\\\"", "\"").Replace("\\\\", "\\"); }
    }
}