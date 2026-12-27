using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ZeroBuilder.Control
{
    [DataContract]
    public sealed class InstalledVersionInfo
    {
        [DataMember(Name = "version")] public string Version { get; set; } = string.Empty;
        [DataMember(Name = "iconPack")] public string IconPack { get; set; } = "WindowsDefault";
        [DataMember(Name = "iconTintHex")] public string IconTintHex { get; set; } = "Default";
        [DataMember(Name = "builtUtc")] public string BuiltUtc { get; set; } = string.Empty;
        [DataMember(Name = "editionName")] public string EditionName { get; set; } = string.Empty;
        public bool IsLegacyDetected { get; set; }
        public int IconFileCount { get; set; }
    }

    public sealed class ReleaseCheckResult
    {
        public bool Succeeded { get; set; }
        public string LatestVersion { get; set; } = string.Empty;
        public string TagName { get; set; } = string.Empty;
        public string ReleaseNotes { get; set; } = string.Empty;
        public string ReleaseUrl { get; set; } = string.Empty;
        public string UpdatePackUrl { get; set; } = string.Empty;
        public string Sha256SumsUrl { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public bool IsUpdateAvailable { get; set; }
    }

    public sealed class TweakItem : INotifyPropertyChanged
    {
        private bool _isEnabled;

        public TweakItem(string id, string category, string title, string description, bool isEnabled)
        {
            Id = id;
            Category = category;
            Title = title;
            Description = description;
            _isEnabled = isEnabled;
        }

        public string Id { get; }
        public string Category { get; }
        public string Title { get; }
        public string Description { get; }

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled == value) return;
                _isEnabled = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class StarterAppChoice : INotifyPropertyChanged
    {
        private bool _isSelected;
        private bool _isInstalled;
        public StarterAppChoice(string id, string name, string summary) { Id = id; Name = name; Summary = summary; }
        public string Id { get; }
        public string Name { get; }
        public string Summary { get; }
        public bool IsInstalled
        {
            get => _isInstalled;
            set
            {
                if (_isInstalled == value) return;
                _isInstalled = value;
                if (_isInstalled && _isSelected)
                {
                    _isSelected = false;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInstalled)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSelect)));
            }
        }
        public bool CanSelect => !_isInstalled;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                bool next = !_isInstalled && value;
                if (_isSelected == next) return;
                _isSelected = next;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public static class ControlEngine
    {
        public const string CurrentAppVersion = "1.5.15";
        public static readonly string WindowsDir = GetFolderOrFallback(Environment.SpecialFolder.Windows, @"C:\Windows");
        public static readonly string ProgramFilesDir = GetFolderOrFallback(Environment.SpecialFolder.ProgramFiles, @"C:\Program Files");
        public static readonly string InstallDir = Path.Combine(ProgramFilesDir, "Project Zero");
        public static readonly string SetupDir = Path.Combine(WindowsDir, "Setup", "ProjectZero");
        public static readonly string IconsDir = Path.Combine(WindowsDir, "Web", "ProjectZero", "Icons");
        public static readonly string IconsOriginalDir = Path.Combine(IconsDir, "Originals");
        public static readonly string LogsDir = Path.Combine(WindowsDir, "Setup", "Scripts");
        public static readonly string VersionJsonPath = Path.Combine(InstallDir, "version.json");
        public const string RepoLatestApi = "https://api.github.com/repos/SoimulAuriu2/project-zero/releases/latest";
        public const string TrustedReleaseDownloadPrefix = "https://github.com/SoimulAuriu2/project-zero/releases/download/";
        public const string TrustedReleasePagePrefix = "https://github.com/SoimulAuriu2/project-zero/releases/";

        private static readonly Regex Sha256UpdatePackRegex = new Regex(
            @"^([0-9a-fA-F]{64})\s+\*?ProjectZero-UpdatePack-win-x64\.zip$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [DataContract]
        private sealed class GitHubReleaseDto
        {
            [DataMember(Name = "tag_name")] public string? TagName { get; set; }
            [DataMember(Name = "html_url")] public string? HtmlUrl { get; set; }
            [DataMember(Name = "body")] public string? Body { get; set; }
            [DataMember(Name = "assets")] public List<GitHubAssetDto>? Assets { get; set; }
        }

        [DataContract]
        private sealed class GitHubAssetDto
        {
            [DataMember(Name = "name")] public string? Name { get; set; }
            [DataMember(Name = "browser_download_url")] public string? BrowserDownloadUrl { get; set; }
        }

        private static readonly HashSet<string> TrustedDownloadHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "github.com",
            "api.github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com"
        };

        private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

        private static string GetFolderOrFallback(Environment.SpecialFolder folder, string fallback)
        {
            try
            {
                string path = Environment.GetFolderPath(folder);
                return string.IsNullOrWhiteSpace(path) ? fallback : path;
            }
            catch
            {
                return fallback;
            }
        }

        private static HttpClient CreateSharedHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"ProjectZeroControl/{CurrentAppVersion}");
            return client;
        }

        private static async Task<HttpResponseMessage> GetTrustedAsync(string initialUrl, CancellationToken ct)
        {
            string current = initialUrl;
            for (int hop = 0; hop <= 5; hop++)
            {
                if (!IsTrustedGitHubUrl(current))
                {
                    throw new InvalidOperationException($"Blocked untrusted URL: {current}");
                }

                var resp = await SharedHttpClient.GetAsync(current, ct).ConfigureAwait(false);
                int status = (int)resp.StatusCode;
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                {
                    var loc = resp.Headers.Location;
                    resp.Dispose();
                    if (loc == null) throw new InvalidOperationException("Redirect missing Location header.");
                    current = loc.IsAbsoluteUri ? loc.AbsoluteUri : new Uri(new Uri(current), loc).AbsoluteUri;
                    continue;
                }
                return resp;
            }
            throw new InvalidOperationException("Too many redirects while fetching GitHub resource.");
        }

        public static bool IsTrustedReleasePageUrl(string? url) =>
            !string.IsNullOrWhiteSpace(url) &&
            url!.StartsWith(TrustedReleasePagePrefix, StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        private static bool IsTrustedReleaseDownloadUrl(string? url) =>
            !string.IsNullOrWhiteSpace(url) &&
            url!.StartsWith(TrustedReleaseDownloadPrefix, StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        private static bool IsTrustedGitHubUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            return TrustedDownloadHosts.Contains(uri.Host);
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PathMakeSystemFolderW(string pszPath);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteFileW(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
            int impersonationLevel, int tokenType, out IntPtr phNewToken);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessWithTokenW(
            IntPtr hToken, int dwLogonFlags, string? lpApplicationName, string lpCommandLine,
            int dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        private static IntPtr TryCaptureExplorerPrimaryToken()
        {
            const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
            const uint TOKEN_DUPLICATE = 0x0002;
            const uint TOKEN_QUERY = 0x0008;
            const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
            const uint MAXIMUM_ALLOWED = 0x02000000;
            IntPtr hProc = IntPtr.Zero;
            IntPtr hTok = IntPtr.Zero;
            IntPtr hDup = IntPtr.Zero;
            Process[] procs = Array.Empty<Process>();
            try
            {
                procs = Process.GetProcessesByName("explorer");
                if (procs.Length == 0) return IntPtr.Zero;
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, procs[0].Id);
                if (hProc == IntPtr.Zero) return IntPtr.Zero;
                if (!OpenProcessToken(hProc, TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY, out hTok)) return IntPtr.Zero;
                if (!DuplicateTokenEx(hTok, MAXIMUM_ALLOWED, IntPtr.Zero, 2 /* SecurityImpersonation */, 1 /* TokenPrimary */, out hDup))
                    return IntPtr.Zero;
                IntPtr ret = hDup;
                hDup = IntPtr.Zero;
                return ret;
            }
            catch
            {
                return IntPtr.Zero;
            }
            finally
            {
                foreach (var p in procs) { try { p.Dispose(); } catch { } }
                if (hDup != IntPtr.Zero) CloseHandle(hDup);
                if (hTok != IntPtr.Zero) CloseHandle(hTok);
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
        }

        private static void RelaunchExplorerNonElevated(IntPtr explorerToken)
        {
            string explorerPath = Path.Combine(WindowsDir, "explorer.exe");
            if (explorerToken != IntPtr.Zero)
            {
                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), lpDesktop = @"winsta0\default" };
                PROCESS_INFORMATION pi;
                if (CreateProcessWithTokenW(explorerToken, 0, explorerPath, $"\"{explorerPath}\"", 0, IntPtr.Zero, WindowsDir, ref si, out pi))
                {
                    if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                    if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                    return;
                }
            }
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(explorerPath) { UseShellExecute = true })) { }
            }
            catch { }
        }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        private static void BroadcastSettingChange(string area)
        {
            try
            {
                SendMessageTimeoutW(new IntPtr(0xFFFF), 0x001A, UIntPtr.Zero, area, 0x0002, 1500, out _);
            }
            catch { }
        }

        private static readonly (string Clsid, string ValueName, string IcoFile)[] ClsidMap =
        {
            ("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "", "this-pc.ico"),
            ("{59031A47-3F72-44A7-89C5-5595FE6B30EE}", "", "user-folder.ico"),
            ("{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "", "network.ico"),
            ("{645FF040-5081-101B-9F08-00AA002F954E}", "", "recycle-empty.ico"),
            ("{645FF040-5081-101B-9F08-00AA002F954E}", "empty", "recycle-empty.ico"),
            ("{645FF040-5081-101B-9F08-00AA002F954E}", "full", "recycle-full.ico"),
            ("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", "", "control-panel.ico"),
            ("{26EE0668-A00A-44D7-9371-BEB064C98683}", "", "control-panel.ico"),
            ("{ED7BA470-8E54-465E-825C-99712043E01C}", "", "control-panel.ico"),
            ("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}", "", "folder-desktop.ico"),
            ("{d3162b92-9365-467a-956b-92703aca08af}", "", "folder-documents.ico"),
            ("{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}", "", "folder-documents.ico"),
            ("{088e3905-0323-4b02-9826-5d99428e115f}", "", "folder-downloads.ico"),
            ("{374DE290-123F-4565-9164-39C4925E467B}", "", "folder-downloads.ico"),
            ("{24ad3ad4-a569-4530-98e1-ab02f941dfa4}", "", "folder-pictures.ico"),
            ("{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}", "", "folder-pictures.ico"),
            ("{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}", "", "folder-music.ico"),
            ("{1CF1260C-4DD0-4ebb-811F-33C572699FDE}", "", "folder-music.ico"),
            ("{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}", "", "folder-videos.ico"),
            ("{A0953C92-50DC-43bf-BE83-3742FED03C9C}", "", "folder-videos.ico"),
            ("{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", "", "home.ico"),
            ("{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", "", "gallery.ico"),
            ("{1777F761-68AD-4D8A-87BD-30B759FA33DD}", "", "folder-favorites.ico"),
            ("{BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968}", "", "folder-favorites.ico"),
            ("{56784854-C6CB-462B-8169-88E350ACB882}", "", "user-folder.ico"),
            ("{4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4}", "", "folder.ico"),
            ("{7D1D3A04-DEBB-4115-95CF-2F29DA2920DA}", "", "folder.ico"),
            ("{0DB7E03F-FC29-4DC6-9020-FF41B59E513A}", "", "folder.ico")
        };

        private static readonly (string Key, string Ico)[] ShellIconsMap =
        {
            ("0", "file-generic.ico"), ("1", "file-text.ico"), ("3", "folder.ico"),
            ("4", "folder-open.ico"), ("5", "folder-open.ico"), ("7", "drive-usb.ico"),
            ("8", "drive-fixed.ico"), ("9", "drive-network.ico"), ("10", "drive-network-off.ico"),
            ("11", "drive-optical.ico"), ("15", "drive-network.ico"), ("16", "printer.ico"),
            ("17", "this-pc.ico"), ("18", "network.ico"), ("21", "control-panel.ico"),
            ("29", "shortcut-overlay.ico"), ("31", "recycle-empty.ico"), ("32", "recycle-full.ico"),
            ("77", "uac-shield.ico"), ("106", "settings.ico"), ("107", "drive-os.ico"),
            ("179", "folder-favorites.ico")
        };

        private static readonly Dictionary<string, string> StockProgIdDefaultIcons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Folder"] = @"%SystemRoot%\System32\shell32.dll,3",
            ["Directory"] = @"%SystemRoot%\System32\shell32.dll,3",
            ["Drive"] = @"%SystemRoot%\System32\shell32.dll,8",
            ["txtfile"] = @"%SystemRoot%\system32\imageres.dll,-102",
            ["inifile"] = @"%SystemRoot%\system32\imageres.dll,-69",
            ["inffile"] = @"%SystemRoot%\system32\imageres.dll,-69",
            ["CompressedFolder"] = @"%SystemRoot%\System32\zipfldr.dll",
            ["CABFolder"] = @"%SystemRoot%\system32\cabview.dll,0",
            ["batfile"] = @"%SystemRoot%\System32\imageres.dll,-68",
            ["cmdfile"] = @"%SystemRoot%\System32\imageres.dll,-68",
            ["VBSFile"] = @"%SystemRoot%\System32\WScript.exe,2",
            ["JSFile"] = @"%SystemRoot%\System32\WScript.exe,3",
            ["WSFFile"] = @"%SystemRoot%\System32\WScript.exe,2",
            ["jpegfile"] = @"%SystemRoot%\System32\imageres.dll,-72",
            ["pngfile"] = @"%SystemRoot%\System32\imageres.dll,-83",
            ["giffile"] = @"%SystemRoot%\System32\imageres.dll,-71",
            ["TIFImage.Document"] = @"%SystemRoot%\System32\imageres.dll,-122",
            ["WMP11.AssocFile.MP3"] = @"%SystemRoot%\system32\wmploc.dll,-732",
            ["WMP11.AssocFile.WAV"] = @"%SystemRoot%\system32\wmploc.dll,-734",
            ["WMP11.AssocFile.FLAC"] = @"%SystemRoot%\system32\wmploc.dll,-738",
            ["WMP11.AssocFile.MP4"] = @"%SystemRoot%\system32\wmploc.dll,-730",
            ["WMP11.AssocFile.MKV"] = @"%SystemRoot%\system32\wmploc.dll,-730",
            ["WMP11.AssocFile.AVI"] = @"%SystemRoot%\system32\wmploc.dll,-731",
            ["WMP11.AssocFile.MOV"] = @"%SystemRoot%\system32\wmploc.dll,-730",
            ["Windows.IsoFile"] = @"%SystemRoot%\System32\imageres.dll,-5205",
            ["dllfile"] = @"%SystemRoot%\system32\imageres.dll,-67",
            ["sysfile"] = @"%SystemRoot%\system32\imageres.dll,-67",
            ["Msi.Package"] = @"%SystemRoot%\System32\msiexec.exe,0",
            ["regfile"] = @"%SystemRoot%\regedit.exe,1",
            ["ttffile"] = @"%SystemRoot%\System32\fontext.dll,-419",
            ["otffile"] = @"%SystemRoot%\System32\fontext.dll,-419",
            ["xmlfile"] = @"%SystemRoot%\System32\msxml3.dll,0",
            ["InternetShortcut"] = @"%SystemRoot%\System32\url.dll,5",
            ["htmlfile"] = @"%ProgramFiles%\Internet Explorer\iexplore.exe,-17",
            ["MSEdgeHTM"] = @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe,0",
            ["MSEdgePDF"] = @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe,13"
        };

        private static readonly (string ProgId, string Ico)[] ProgIdMap =
        {
            ("Folder", "folder.ico"), ("Directory", "folder.ico"), ("Drive", "drive-fixed.ico"),
            ("ms-settings", "settings.ico"), ("MSEdgeHTM", "file-web.ico"), ("MSEdgePDF", "file-pdf.ico"),
            ("txtfile", "file-text.ico"), ("rtffile", "file-text.ico"), ("inifile", "file-text.ico"),
            ("CompressedFolder", "file-archive.ico"), ("CABFolder", "file-archive.ico"),
            ("batfile", "file-code.ico"), ("cmdfile", "file-code.ico"), ("VBSFile", "file-code.ico"),
            ("JSFile", "file-code.ico"), ("WSFFile", "file-code.ico"),
            ("jpegfile", "file-image.ico"), ("pngfile", "file-image.ico"), ("Paint.Picture", "file-image.ico"),
            ("giffile", "file-image.ico"), ("TIFImage.Document", "file-image.ico"),
            ("WMP11.AssocFile.MP3", "file-audio.ico"), ("WMP11.AssocFile.WAV", "file-audio.ico"),
            ("WMP11.AssocFile.FLAC", "file-audio.ico"), ("SoundRec", "file-audio.ico"),
            ("WMP11.AssocFile.MP4", "file-video.ico"), ("WMP11.AssocFile.MKV", "file-video.ico"),
            ("WMP11.AssocFile.AVI", "file-video.ico"), ("WMP11.AssocFile.MOV", "file-video.ico"),
            ("Windows.IsoFile", "file-iso.ico"), ("dllfile", "file-dll.ico"), ("sysfile", "file-dll.ico"),
            ("Msi.Package", "file-msi.ico"), ("regfile", "file-reg.ico"),
            ("ttffile", "file-font.ico"), ("otffile", "file-font.ico"),
            ("inffile", "file-config.ico"), ("xmlfile", "file-config.ico"), ("jsonfile", "file-config.ico"),
            ("Microsoft.PowerShellScript.1", "file-ps1.ico"), ("InternetShortcut", "file-web.ico"), ("htmlfile", "file-web.ico")
        };

        public static InstalledVersionInfo DetectInstalledState()
        {
            var info = new InstalledVersionInfo
            {
                IconFileCount = Directory.Exists(IconsDir) ? Directory.GetFiles(IconsDir, "*.ico").Length : 0
            };

            string[] versionCandidates =
            {
                VersionJsonPath,
                Path.Combine(SetupDir, "version.json")
            };

            foreach (var p in versionCandidates)
            {
                if (!File.Exists(p)) continue;
                try
                {
                    using (var fs = File.OpenRead(p))
                    {
                        var ser = new DataContractJsonSerializer(typeof(InstalledVersionInfo));
                        if (ser.ReadObject(fs) is InstalledVersionInfo parsed && !string.IsNullOrWhiteSpace(parsed.Version))
                        {
                            parsed.IconFileCount = info.IconFileCount;
                            return parsed;
                        }
                    }
                }
                catch { }
            }

            var regVer = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "InstalledVersion", null) as string;
            if (!string.IsNullOrWhiteSpace(regVer))
            {
                info.Version = regVer!.Trim();
                info.IconPack = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "IconPack", null) as string)
                    ?? (info.IconFileCount > 0 ? "ProjectZeroMinimal" : "WindowsDefault");
                info.IconTintHex = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "IconTintHex", null) as string) ?? "Default";
                return info;
            }

            // Legacy v1.4.x detection so existing HP Victus / v1.4.7 installs upgrade smoothly to v1.5.0
            if (File.Exists(Path.Combine(SetupDir, "setup-plan.json")) || info.IconFileCount > 0)
            {
                info.IsLegacyDetected = true;
                info.Version = "1.4.7";
                info.IconPack = info.IconFileCount > 0 ? "ProjectZeroMinimal" : "WindowsDefault";
                info.IconTintHex = "Default";
                return info;
            }

            info.Version = "Not installed";
            return info;
        }

        private static void ClearReadOnly(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
                }
            }
            catch { }
        }

        public static void SaveInstalledVersion(string version, string iconPack, string iconTintHex)
        {
            Directory.CreateDirectory(InstallDir);
            string json =
                $"{{\"version\":\"{EscJson(version)}\",\"iconPack\":\"{EscJson(iconPack)}\",\"iconTintHex\":\"{EscJson(iconTintHex)}\",\"builtUtc\":\"{DateTimeOffset.UtcNow:O}\"}}";
            ClearReadOnly(VersionJsonPath);
            File.WriteAllText(VersionJsonPath, json, new UTF8Encoding(false));
            Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "InstalledVersion", version, RegistryValueKind.String);
            Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "IconPack", iconPack, RegistryValueKind.String);
            Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "IconTintHex", iconTintHex, RegistryValueKind.String);
        }

        public static bool IsIconSyncTaskInstalled()
        {
            try
            {
                var p = RunProcess("schtasks.exe", "/query /tn \"ProjectZeroIconSync\"", 6000);
                return p == 0;
            }
            catch { return false; }
        }

        public static void InstallIconSyncTask(bool enable)
        {
            if (!enable)
            {
                RunProcess("schtasks.exe", "/delete /tn \"ProjectZeroIconSync\" /f", 8000);
                return;
            }

            string targetCtrl = Path.Combine(InstallDir, "ProjectZeroControl.exe");
            if (!File.Exists(targetCtrl))
            {
                string selfPath = Assembly.GetExecutingAssembly().Location;
                if (File.Exists(selfPath))
                {
                    Directory.CreateDirectory(InstallDir);
                    ClearReadOnly(targetCtrl);
                    File.Copy(selfPath, targetCtrl, overwrite: true);
                    ClearReadOnly(targetCtrl);
                }
            }
            if (!File.Exists(targetCtrl)) return;

            string escapedExe = targetCtrl.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.4\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger><Enabled>true</Enabled><Delay>PT5S</Delay></LogonTrigger>\r\n" +
                "    <EventTrigger><Enabled>true</Enabled><Subscription>&lt;QueryList&gt;&lt;Query Id=\"0\" Path=\"Microsoft-Windows-WindowsUpdateClient/Operational\"&gt;&lt;Select Path=\"Microsoft-Windows-WindowsUpdateClient/Operational\"&gt;*[System[(EventID=19)]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription></EventTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><GroupId>S-1-5-32-544</GroupId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><StartWhenAvailable>true</StartWhenAvailable></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + escapedExe + "</Command><Arguments>--sync-icons</Arguments></Exec></Actions>\r\n" +
                "</Task>";
            Directory.CreateDirectory(InstallDir);
            string xmlPath = Path.Combine(InstallDir, $".pz_iconsync_{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(xmlPath, xml, Encoding.Unicode);
                RunProcess("schtasks.exe", $"/create /tn \"ProjectZeroIconSync\" /xml \"{xmlPath}\" /f", 10000);
            }
            finally
            {
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
            }
        }

        public static void RunHeadlessIconSyncIfNeeded()
        {
            var state = DetectInstalledState();
            if (!state.IconPack.Equals("ProjectZeroMinimal", StringComparison.OrdinalIgnoreCase)) return;
            if (!Directory.Exists(IconsDir) || Directory.GetFiles(IconsDir, "*.ico").Length == 0) return;

            bool needsRepair = false;
            var shell3 = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons", "3", null) as string;
            var folderDef = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Classes\Folder\DefaultIcon", "", null) as string;
            var edgeDef = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Classes\MSEdgeHTM\DefaultIcon", "", null) as string;

            if (string.IsNullOrEmpty(shell3) || shell3!.IndexOf("ProjectZero\\Icons", StringComparison.OrdinalIgnoreCase) < 0) needsRepair = true;
            if (string.IsNullOrEmpty(folderDef) || folderDef!.IndexOf("ProjectZero\\Icons", StringComparison.OrdinalIgnoreCase) < 0) needsRepair = true;
            if (string.IsNullOrEmpty(edgeDef) || edgeDef!.IndexOf("ProjectZero\\Icons", StringComparison.OrdinalIgnoreCase) < 0) needsRepair = true;

            if (!needsRepair)
            {
                string docsIni = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "desktop.ini");
                if (!File.Exists(docsIni) || !File.ReadAllText(docsIni, Encoding.Unicode).Contains("ProjectZero\\Icons"))
                    needsRepair = true;
            }

            if (needsRepair)
            {
                SyncIcons(rebuildCache: false, restartExplorer: false);
            }
        }

        public static bool SyncIcons(bool rebuildCache, bool restartExplorer)
        {
            if (!Directory.Exists(IconsDir)) return false;
            var iconFiles = Directory.GetFiles(IconsDir, "*.ico");
            if (iconFiles.Length == 0) return false;

            // Strip Zone.Identifier ADS so Windows 11 always trusts the local .ico files
            foreach (var f in iconFiles)
            {
                try { DeleteFileW(f + ":Zone.Identifier"); } catch { }
            }

            Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "Max Cached Icons", "4096", RegistryValueKind.String);
            foreach (var kv in ShellIconsMap)
            {
                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons", kv.Key, $@"{IconsDir}\{kv.Ico},0", RegistryValueKind.String);
            }

            // Write per-user ProgID DefaultIcon overrides so machine-wide HKLM stock defaults stay intact
            foreach (var p in ProgIdMap)
            {
                try { Registry.SetValue($@"HKEY_CURRENT_USER\Software\Classes\{p.ProgId}\DefaultIcon", "", $@"{IconsDir}\{p.Ico},0", RegistryValueKind.String); } catch { }
            }

            foreach (var clsidRoot in new[]
            {
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID",
                @"HKEY_CURRENT_USER\Software\Classes\CLSID",
                @"HKEY_USERS\.DEFAULT\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID",
                @"HKEY_USERS\.DEFAULT\Software\Classes\CLSID"
            })
            {
                foreach (var c in ClsidMap)
                {
                    try { Registry.SetValue($@"{clsidRoot}\{c.Clsid}\DefaultIcon", c.ValueName, $@"{IconsDir}\{c.IcoFile},0", RegistryValueKind.ExpandString); } catch { }
                }
            }

            var folders = new (string Path, string Ico, int ResId)[]
            {
                (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "folder-desktop.ico", -21769),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "folder-documents.ico", -21770),
                (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "folder-downloads.ico", -21798),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "folder-pictures.ico", -21779),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "folder-music.ico", -21790),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "folder-videos.ico", -21791),
                (Environment.GetFolderPath(Environment.SpecialFolder.Favorites), "folder-favorites.ico", -21796)
            };

            foreach (var f in folders)
            {
                if (string.IsNullOrWhiteSpace(f.Path) || !Directory.Exists(f.Path)) continue;
                string icoPath = Path.Combine(IconsDir, f.Ico);
                if (!File.Exists(icoPath)) continue;
                try
                {
                    string ini = Path.Combine(f.Path, "desktop.ini");
                    if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
                    string content =
                        $"[.ShellClassInfo]{Environment.NewLine}" +
                        $"LocalizedResourceName=@%SystemRoot%\\system32\\shell32.dll,{f.ResId}{Environment.NewLine}" +
                        $"IconResource={icoPath},0{Environment.NewLine}";
                    File.WriteAllText(ini, content, Encoding.Unicode);
                    File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
                    try { PathMakeSystemFolderW(f.Path); } catch { }
                    new DirectoryInfo(f.Path).Attributes |= FileAttributes.ReadOnly;
                }
                catch { }
            }

            ApplyShortcutIcons();

            if (rebuildCache)
            {
                ClearAndRefreshIconCache(restartExplorer);
            }
            else
            {
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                RunProcess("ie4uinit.exe", "-show", 8000);
            }
            return true;
        }

        private static void ApplyShortcutIcons()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            string commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            string userPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

            var targets = new (string Ico, string[] Lnks)[]
            {
                ("explorer.ico", new[]
                {
                    Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\File Explorer.lnk"),
                    Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\File Explorer.lnk")
                }),
                ("control-panel.ico", new[]
                {
                    Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\System Tools\Control Panel.lnk")
                }),
                ("edge.ico", new[]
                {
                    Path.Combine(publicDesktop, "Microsoft Edge.lnk"),
                    Path.Combine(userDesktop, "Microsoft Edge.lnk"),
                    Path.Combine(commonPrograms, "Microsoft Edge.lnk"),
                    Path.Combine(userPrograms, "Microsoft Edge.lnk"),
                    Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Microsoft Edge.lnk")
                })
            };

            foreach (var t in targets)
            {
                string icoPath = Path.Combine(IconsDir, t.Ico);
                if (!File.Exists(icoPath)) continue;
                foreach (var lnk in t.Lnks)
                {
                    if (!File.Exists(lnk)) continue;
                    SetShortcutIcon(lnk, icoPath + ",0");
                }
            }
        }

        public static void RestartExplorerSafely()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("explorer"))
                {
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                }

                // Give Windows AutoRestartShell a moment to respawn Explorer unelevated
                for (int i = 0; i < 10; i++)
                {
                    if (Process.GetProcessesByName("explorer").Length > 0) return;
                    Thread.Sleep(150);
                }

                if (Process.GetProcessesByName("explorer").Length == 0)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                }
            }
            catch { }
        }

        private static void RestoreShortcutIcons()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            string commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            string userPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string sysDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            string defaultAppData = Path.Combine(sysDrive + @"\", @"Users\Default\AppData\Roaming");

            var targets = new (string StockIcon, string[] Lnks)[]
            {
                (@"%SystemRoot%\explorer.exe,0", new[]
                {
                    Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\File Explorer.lnk"),
                    Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\File Explorer.lnk"),
                    Path.Combine(defaultAppData, @"Microsoft\Windows\Start Menu\Programs\File Explorer.lnk")
                }),
                (@"%SystemRoot%\System32\imageres.dll,-27", new[]
                {
                    Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\System Tools\Control Panel.lnk"),
                    Path.Combine(defaultAppData, @"Microsoft\Windows\Start Menu\Programs\System Tools\Control Panel.lnk")
                }),
                (@"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe,0", new[]
                {
                    Path.Combine(publicDesktop, "Microsoft Edge.lnk"),
                    Path.Combine(userDesktop, "Microsoft Edge.lnk"),
                    Path.Combine(commonPrograms, "Microsoft Edge.lnk"),
                    Path.Combine(userPrograms, "Microsoft Edge.lnk"),
                    Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Microsoft Edge.lnk")
                })
            };

            foreach (var t in targets)
            {
                foreach (var lnk in t.Lnks)
                {
                    if (!File.Exists(lnk)) continue;
                    string? cur = GetShortcutIcon(lnk);
                    if (!string.IsNullOrEmpty(cur) && cur!.IndexOf(@"ProjectZero\Icons", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        SetShortcutIcon(lnk, t.StockIcon);
                    }
                }
            }
        }

        public static void ClearAndRefreshIconCache(bool restartExplorer)
        {
            const string winlogonKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
            int? prevAutoRestart = null;
            IntPtr explorerToken = IntPtr.Zero;

            try
            {
                if (restartExplorer)
                {
                    explorerToken = TryCaptureExplorerPrimaryToken();
                    try
                    {
                        using (var wl = Registry.LocalMachine.OpenSubKey(winlogonKey, true))
                        {
                            if (wl != null)
                            {
                                if (wl.GetValue("AutoRestartShell") is int v) prevAutoRestart = v;
                                wl.SetValue("AutoRestartShell", 0, RegistryValueKind.DWord);
                            }
                        }
                    }
                    catch { }

                    RunProcess("taskkill.exe", "/f /im explorer.exe", 5000);
                    for (int i = 0; i < 20; i++)
                    {
                        var running = Process.GetProcessesByName("explorer");
                        int count = running.Length;
                        foreach (var p in running) { try { p.Dispose(); } catch { } }
                        if (count == 0) break;
                        Thread.Sleep(150);
                    }
                }

                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string db = Path.Combine(local, "IconCache.db");
                if (File.Exists(db)) { try { File.SetAttributes(db, FileAttributes.Normal); File.Delete(db); } catch { } }

                string expDir = Path.Combine(local, @"Microsoft\Windows\Explorer");
                if (Directory.Exists(expDir))
                {
                    foreach (var pat in new[] { "iconcache*.db", "thumbcache*.db" })
                    {
                        foreach (var f in Directory.GetFiles(expDir, pat))
                        {
                            try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
                        }
                    }
                }

                RunProcess("ie4uinit.exe", "-ClearIconCache", 8000);
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                RunProcess("ie4uinit.exe", "-show", 8000);
            }
            catch { }
            finally
            {
                if (restartExplorer)
                {
                    try
                    {
                        using (var wl = Registry.LocalMachine.OpenSubKey(winlogonKey, true))
                        {
                            if (wl != null) wl.SetValue("AutoRestartShell", prevAutoRestart ?? 1, RegistryValueKind.DWord);
                        }
                    }
                    catch { }

                    try
                    {
                        var running = Process.GetProcessesByName("explorer");
                        int count = running.Length;
                        foreach (var p in running) { try { p.Dispose(); } catch { } }
                        if (count == 0)
                        {
                            RelaunchExplorerNonElevated(explorerToken);
                        }
                    }
                    catch { }
                }
                if (explorerToken != IntPtr.Zero) CloseHandle(explorerToken);
            }
        }

        public static void RestoreStockIcons()
        {
            InstallIconSyncTask(false);
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", true)?.DeleteValue("Max Cached Icons", false); } catch { }
            using (var si = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons", true))
            {
                if (si != null)
                {
                    try { si.DeleteValue("2", false); } catch { }
                    foreach (var kv in ShellIconsMap)
                    {
                        try { si.DeleteValue(kv.Key, false); } catch { }
                    }
                }
            }

            // Clean per-user ProgID overrides
            using (var cuRoot = Registry.CurrentUser.OpenSubKey(@"Software\Classes", true))
            {
                if (cuRoot != null)
                {
                    foreach (var p in ProgIdMap)
                    {
                        try
                        {
                            string? val;
                            using (var dk = cuRoot.OpenSubKey(p.ProgId + @"\DefaultIcon"))
                            {
                                val = dk?.GetValue("") as string;
                            }
                            if (val != null && val.IndexOf(@"ProjectZero\Icons", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                cuRoot.DeleteSubKeyTree(p.ProgId + @"\DefaultIcon", false);
                            }
                        }
                        catch { }
                    }
                }
            }

            // Repair HKLM ProgID DefaultIcons overwritten by earlier builds with exact stock Windows 11 values
            using (var lmRoot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes", true))
            {
                if (lmRoot != null)
                {
                    foreach (var p in ProgIdMap)
                    {
                        try
                        {
                            string? val;
                            using (var dk = lmRoot.OpenSubKey(p.ProgId + @"\DefaultIcon"))
                            {
                                val = dk?.GetValue("") as string;
                            }
                            if (val != null && val.IndexOf(@"ProjectZero\Icons", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                if (StockProgIdDefaultIcons.TryGetValue(p.ProgId, out string stockVal))
                                {
                                    using (var dk = lmRoot.CreateSubKey(p.ProgId + @"\DefaultIcon"))
                                    {
                                        dk?.SetValue("", stockVal, RegistryValueKind.ExpandString);
                                    }
                                }
                                else
                                {
                                    lmRoot.DeleteSubKeyTree(p.ProgId + @"\DefaultIcon", false);
                                }
                            }
                        }
                        catch { }
                    }
                }
            }

            // Clean CLSID DefaultIcon overrides across current user, .DEFAULT, and any HKLM entries pointing to ProjectZero\Icons
            var clsidBases = new (RegistryKey Hive, string Path, bool CheckValue)[]
            {
                (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID", false),
                (Registry.CurrentUser, @"Software\Classes\CLSID", false),
                (Registry.Users, @".DEFAULT\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID", false),
                (Registry.Users, @".DEFAULT\Software\Classes\CLSID", false),
                (Registry.LocalMachine, @"SOFTWARE\Classes\CLSID", true)
            };
            foreach (var b in clsidBases)
            {
                foreach (var c in ClsidMap)
                {
                    try
                    {
                        if (!b.CheckValue)
                        {
                            b.Hive.DeleteSubKeyTree($@"{b.Path}\{c.Clsid}\DefaultIcon", false);
                        }
                        else
                        {
                            string? val;
                            using (var dk = b.Hive.OpenSubKey($@"{b.Path}\{c.Clsid}\DefaultIcon"))
                            {
                                val = dk?.GetValue(c.ValueName) as string;
                            }
                            if (val != null && val.IndexOf(@"ProjectZero\Icons", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                b.Hive.DeleteSubKeyTree($@"{b.Path}\{c.Clsid}\DefaultIcon", false);
                            }
                        }
                    }
                    catch { }
                }
            }

            string sysDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            var profileRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Path.Combine(sysDrive + @"\", @"Users\Default")
            };
            foreach (var prof in profileRoots)
            {
                if (string.IsNullOrWhiteSpace(prof) || !Directory.Exists(prof)) continue;
                foreach (var name in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "Favorites" })
                {
                    try
                    {
                        string dir = Path.Combine(prof, name);
                        string ini = Path.Combine(dir, "desktop.ini");
                        if (!File.Exists(ini)) continue;
                        var lines = File.ReadAllLines(ini, Encoding.Unicode);
                        if (!lines.Any(l => l.IndexOf(@"ProjectZero\Icons", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                        File.SetAttributes(ini, FileAttributes.Normal);
                        var kept = lines.Where(l => !l.StartsWith("IconResource=", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (kept.Any(l => l.StartsWith("LocalizedResourceName=", StringComparison.OrdinalIgnoreCase)))
                        {
                            File.WriteAllLines(ini, kept, Encoding.Unicode);
                            File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
                        }
                        else
                        {
                            File.Delete(ini);
                        }
                    }
                    catch { }
                }
            }

            RestoreShortcutIcons();

            var state = DetectInstalledState();
            SaveInstalledVersion(state.Version == "Not installed" ? CurrentAppVersion : state.Version, "WindowsDefault", "Default");
            ClearAndRefreshIconCache(restartExplorer: true);
        }

        public static byte[] RenderPreviewIconBytes(byte[] rawIcoBytes, string tintHex)
        {
            if (TryParseHexRgb(tintHex, out double targetHue, out double targetSat))
            {
                return TintIcoBytes(rawIcoBytes, targetHue, targetSat);
            }
            return rawIcoBytes;
        }

        public static (bool Ok, string Message) ApplyIconTintAndSync(string tintHex, string? sourceIconsDir = null)
        {
            bool hasExternalSource = !string.IsNullOrWhiteSpace(sourceIconsDir) && Directory.Exists(sourceIconsDir);
            Directory.CreateDirectory(IconsDir);

            if (hasExternalSource)
            {
                var srcFiles = Directory.GetFiles(sourceIconsDir!, "*.ico");
                if (srcFiles.Length > 0)
                {
                    Directory.CreateDirectory(IconsOriginalDir);
                    foreach (var f in srcFiles)
                    {
                        string dest = Path.Combine(IconsOriginalDir, Path.GetFileName(f));
                        ClearReadOnly(dest);
                        File.Copy(f, dest, overwrite: true);
                        ClearReadOnly(dest);
                        try { DeleteFileW(dest + ":Zone.Identifier"); } catch { }
                    }
                }
            }
            else if (!Directory.Exists(IconsOriginalDir) || Directory.GetFiles(IconsOriginalDir, "*.ico").Length == 0)
            {
                var existing = Directory.Exists(IconsDir) ? Directory.GetFiles(IconsDir, "*.ico") : Array.Empty<string>();
                if (existing.Length > 0)
                {
                    Directory.CreateDirectory(IconsOriginalDir);
                    foreach (var f in existing)
                    {
                        string dest = Path.Combine(IconsOriginalDir, Path.GetFileName(f));
                        ClearReadOnly(dest);
                        File.Copy(f, dest, overwrite: true);
                        ClearReadOnly(dest);
                        try { DeleteFileW(dest + ":Zone.Identifier"); } catch { }
                    }
                }
            }

            string readDir = Directory.Exists(IconsOriginalDir) && Directory.GetFiles(IconsOriginalDir, "*.ico").Length > 0
                ? IconsOriginalDir
                : IconsDir;

            if (!Directory.Exists(readDir))
            {
                return (false, "No custom icons installed yet. Run an update from the Updates tab first.");
            }

            var files = Directory.GetFiles(readDir, "*.ico");
            if (files.Length == 0)
            {
                return (false, "No custom icons installed yet. Run an update from the Updates tab first.");
            }

            bool hasTint = TryParseHexRgb(tintHex, out double targetHue, out double targetSat);
            if (hasTint)
            {
                foreach (var f in files)
                {
                    byte[] raw = File.ReadAllBytes(f);
                    byte[] tinted = TintIcoBytes(raw, targetHue, targetSat);
                    string dest = Path.Combine(IconsDir, Path.GetFileName(f));
                    ClearReadOnly(dest);
                    File.WriteAllBytes(dest, tinted);
                    try { DeleteFileW(dest + ":Zone.Identifier"); } catch { }
                }
            }
            else
            {
                foreach (var f in files)
                {
                    string dest = Path.Combine(IconsDir, Path.GetFileName(f));
                    if (!string.Equals(Path.GetFullPath(f), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    {
                        ClearReadOnly(dest);
                        File.Copy(f, dest, overwrite: true);
                        ClearReadOnly(dest);
                    }
                    try { DeleteFileW(dest + ":Zone.Identifier"); } catch { }
                }
            }

            var state = DetectInstalledState();
            SaveInstalledVersion(state.Version == "Not installed" ? CurrentAppVersion : state.Version, "ProjectZeroMinimal", hasTint ? tintHex : "Default");
            SyncIcons(rebuildCache: true, restartExplorer: true);
            return (true, hasTint ? $"Applied anodized finish {tintHex}." : "Restored original Titanium-Slate finish.");
        }

        public static async Task<ReleaseCheckResult> CheckLatestReleaseAsync()
        {
            var res = new ReleaseCheckResult();
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                using (var resp = await GetTrustedAsync(RepoLatestApi, cts.Token).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    byte[] bodyBytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    var serializer = new DataContractJsonSerializer(typeof(GitHubReleaseDto));
                    GitHubReleaseDto? dto;
                    using (var ms = new MemoryStream(bodyBytes))
                    {
                        dto = serializer.ReadObject(ms) as GitHubReleaseDto;
                    }
                    if (dto == null || string.IsNullOrWhiteSpace(dto.TagName))
                    {
                        res.ErrorMessage = "Unexpected response format from GitHub Releases API.";
                        return res;
                    }

                    res.TagName = dto.TagName ?? string.Empty;
                    res.LatestVersion = res.TagName.TrimStart('v', 'V');
                    res.ReleaseUrl = IsTrustedReleasePageUrl(dto.HtmlUrl)
                        ? dto.HtmlUrl!
                        : "https://github.com/SoimulAuriu2/project-zero/releases";
                    res.ReleaseNotes = (dto.Body ?? string.Empty).Replace("\r\n", "\n");

                    if (dto.Assets != null)
                    {
                        foreach (var asset in dto.Assets)
                        {
                            string url = asset.BrowserDownloadUrl ?? string.Empty;
                            if (!IsTrustedReleaseDownloadUrl(url)) continue;
                            if (string.Equals(asset.Name, "ProjectZero-UpdatePack-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                                res.UpdatePackUrl = url;
                            else if (string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                                res.Sha256SumsUrl = url;
                        }
                    }

                    var current = DetectInstalledState();
                    res.IsUpdateAvailable = CompareVersions(res.LatestVersion, current.Version) > 0;
                    res.Succeeded = true;
                }
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.Message;
            }
            return res;
        }

        private static void ExtractZipSafelyFromMemory(byte[] zipBytes, string extractDir)
        {
            Directory.CreateDirectory(extractDir);
            string baseDir = Path.GetFullPath(extractDir);
            if (!baseDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                baseDir += Path.DirectorySeparatorChar;
            }

            using (var ms = new MemoryStream(zipBytes, writable: false))
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                foreach (var entry in archive.Entries)
                {
                    string targetPath = Path.GetFullPath(Path.Combine(baseDir, entry.FullName));
                    if (!targetPath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Blocked unsafe archive path: {entry.FullName}");
                    }

                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(targetPath);
                        continue;
                    }

                    string? parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    ClearReadOnly(targetPath);
                    entry.ExtractToFile(targetPath, overwrite: true);
                    ClearReadOnly(targetPath);
                }
            }
        }

        public static async Task<(bool Ok, string Message)> ApplyGitHubUpdateAsync(
            ReleaseCheckResult release,
            Action<int, string> reportProgress)
        {
            if (!IsTrustedReleaseDownloadUrl(release.UpdatePackUrl))
            {
                return (false, "Release does not include a trusted ProjectZero-UpdatePack-win-x64.zip download URL.");
            }

            if (!IsTrustedReleaseDownloadUrl(release.Sha256SumsUrl))
            {
                return (false, "Release is missing SHA256SUMS.txt. Update aborted because checksum verification is required.");
            }

            string stagingRoot = Path.Combine(InstallDir, ".update-staging");
            string tempDir = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                {
                    reportProgress(15, $"Downloading update pack v{release.LatestVersion}...");
                    byte[] zipBytes;
                    using (var resp = await GetTrustedAsync(release.UpdatePackUrl, cts.Token).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        zipBytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }

                    reportProgress(35, "Verifying SHA-256 checksum...");
                    string sums;
                    using (var resp = await GetTrustedAsync(release.Sha256SumsUrl, cts.Token).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        sums = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }

                    string? expectedHash = null;
                    foreach (var line in sums.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var m = Sha256UpdatePackRegex.Match(line.Trim());
                        if (m.Success)
                        {
                            expectedHash = m.Groups[1].Value;
                            break;
                        }
                    }

                    if (string.IsNullOrWhiteSpace(expectedHash))
                    {
                        return (false, "SHA256SUMS.txt does not contain a valid SHA-256 entry for ProjectZero-UpdatePack-win-x64.zip. Update aborted.");
                    }

                    string actualHash;
                    using (var sha = SHA256.Create())
                    {
                        actualHash = BitConverter.ToString(sha.ComputeHash(zipBytes)).Replace("-", "").ToLowerInvariant();
                    }

                    if (!string.Equals(actualHash, expectedHash!.Trim().ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        return (false, $"SHA-256 verification failed! Expected {expectedHash}, got {actualHash}. Update aborted.");
                    }

                    reportProgress(50, "Extracting verified update pack...");
                    string extractDir = Path.Combine(tempDir, "extracted");
                    ExtractZipSafelyFromMemory(zipBytes, extractDir);

                    var currentState = DetectInstalledState();

                    reportProgress(65, "Updating icons and re-applying hotfixes (keeping all data & apps)...");
                    string newIconsDir = Path.Combine(extractDir, "Icons");
                    if (Directory.Exists(newIconsDir))
                    {
                        Directory.CreateDirectory(IconsDir);
                        if (currentState.IconPack.Equals("ProjectZeroMinimal", StringComparison.OrdinalIgnoreCase))
                        {
                            ApplyIconTintAndSync(currentState.IconTintHex, newIconsDir);
                        }
                        else
                        {
                            foreach (var f in Directory.GetFiles(newIconsDir, "*.ico"))
                            {
                                string dest = Path.Combine(IconsDir, Path.GetFileName(f));
                                ClearReadOnly(dest);
                                File.Copy(f, dest, overwrite: true);
                                ClearReadOnly(dest);
                            }
                        }
                    }

                    // Hotfix 1: Remove legacy HKLM AppPrivacy\LetAppsRunInBackground=2 that froze Settings during updates
                    try
                    {
                        using (var ap = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", true))
                        {
                            if (ap != null && ap.GetValue("LetAppsRunInBackground") is int v && v == 2)
                            {
                                ap.DeleteValue("LetAppsRunInBackground", false);
                            }
                        }
                    }
                    catch { }

                    // Hotfix 2: Add Edge first-run policies if Edge policy key is already enabled
                    try
                    {
                        using (var edge = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Edge", true))
                        {
                            if (edge != null)
                            {
                                edge.SetValue("HideFirstRunExperience", 1, RegistryValueKind.DWord);
                                edge.SetValue("AutoImportAtFirstRun", 4, RegistryValueKind.DWord);
                                edge.SetValue("ShowRecommendationsEnabled", 0, RegistryValueKind.DWord);
                                edge.SetValue("PromotionalTabsEnabled", 0, RegistryValueKind.DWord);
                            }
                        }
                    }
                    catch { }

                    reportProgress(82, "Updating Project Zero Control & Start Menu shortcuts...");
                    Directory.CreateDirectory(InstallDir);
                    string newCtrl = Path.Combine(extractDir, "ProjectZeroControl.exe");
                    string targetCtrl = Path.Combine(InstallDir, "ProjectZeroControl.exe");
                    if (File.Exists(newCtrl))
                    {
                        string selfPath = Assembly.GetExecutingAssembly().Location;
                        string? movedOldPath = null;
                        if (string.Equals(Path.GetFullPath(selfPath), Path.GetFullPath(targetCtrl), StringComparison.OrdinalIgnoreCase))
                        {
                            string oldPath = targetCtrl + ".old";
                            try { if (File.Exists(oldPath)) { ClearReadOnly(oldPath); File.Delete(oldPath); } } catch { }
                            ClearReadOnly(targetCtrl);
                            File.Move(targetCtrl, oldPath);
                            movedOldPath = oldPath;
                        }
                        try
                        {
                            ClearReadOnly(targetCtrl);
                            File.Copy(newCtrl, targetCtrl, overwrite: true);
                            ClearReadOnly(targetCtrl);
                        }
                        catch
                        {
                            if (movedOldPath != null && File.Exists(movedOldPath) && !File.Exists(targetCtrl))
                            {
                                try { File.Move(movedOldPath, targetCtrl); } catch { }
                            }
                            throw;
                        }
                    }

                    string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Project Zero");
                    Directory.CreateDirectory(smDir);
                    CreateShortcut(Path.Combine(smDir, "Project Zero Control.lnk"), targetCtrl, "", targetCtrl, "Update Project Zero, sync icons, and toggle tweaks.");

                    if (currentState.IconPack.Equals("ProjectZeroMinimal", StringComparison.OrdinalIgnoreCase))
                    {
                        InstallIconSyncTask(true);
                    }

                    SaveInstalledVersion(release.LatestVersion, currentState.IconPack, currentState.IconTintHex);
                    reportProgress(100, $"Updated to v{release.LatestVersion} cleanly.");
                    return (true, $"Updated cleanly from v{currentState.Version} to v{release.LatestVersion}. Click Restart Control to load the updated app.");
                }
            }
            catch (Exception ex)
            {
                return (false, "Update failed: " + ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
                try { if (Directory.Exists(stagingRoot) && Directory.GetFileSystemEntries(stagingRoot).Length == 0) Directory.Delete(stagingRoot); } catch { }
            }
        }

        public static List<TweakItem> LoadLiveTweaks()
        {
            return new List<TweakItem>
            {
                new TweakItem("dark-mode", "Appearance & Explorer", "Dark Mode", "Uses dark theme for Windows shell and apps.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0),
                new TweakItem("file-ext", "Appearance & Explorer", "Show File Extensions", "Displays .txt, .exe, .zip extensions in File Explorer.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 1) == 0),
                new TweakItem("hidden-files", "Appearance & Explorer", "Show Hidden Files", "Shows hidden files and folders in Explorer.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Hidden", 2) == 1),
                new TweakItem("launch-this-pc", "Appearance & Explorer", "Open Explorer to This PC", "Opens File Explorer directly to This PC instead of Home.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "LaunchTo", 2) == 1),
                new TweakItem("compact-explorer", "Appearance & Explorer", "Compact Explorer View", "Reduces vertical padding between rows in File Explorer.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "UseCompactMode", 0) == 1),
                new TweakItem("classic-menu", "Appearance & Explorer", "Classic Right-Click Menu", "Uses the full Windows 10 style context menu.", SubKeyExists(Registry.CurrentUser, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32")),
                new TweakItem("end-task", "Appearance & Explorer", "End Task on Taskbar Right-Click", "Adds quick End Task to taskbar app menus.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings", "TaskbarEndTask", 0) == 1),
                new TweakItem("hide-widgets", "Appearance & Explorer", "Hide Widgets Button", "Hides taskbar Widgets button and disables feed policy.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 1) == 0),
                new TweakItem("hide-taskbar-search", "Appearance & Explorer", "Hide Taskbar Search Box", "Removes the Search bar from the taskbar (Start typing still works).", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 1) == 0),
                new TweakItem("hide-task-view", "Appearance & Explorer", "Hide Task View Button", "Removes the Task View button from the taskbar.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowTaskViewButton", 1) == 0),
                new TweakItem("taskbar-left", "Appearance & Explorer", "Left-Aligned Taskbar", "Moves taskbar icons to the left side.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAl", 1) == 0),
                new TweakItem("disable-transparency", "Appearance & Explorer", "Disable Window Transparency", "Turns off Mica/Acrylic blur for faster DWM compositing.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) == 0),
                new TweakItem("disable-telemetry", "Privacy & Edge", "Diagnostic Data = Required Only", "Sets AllowTelemetry=1 (Windows Update & Defender stay intact).", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 3) == 1),
                new TweakItem("disable-ads", "Privacy & Edge", "Disable Advertising ID", "Turns off cross-app Advertising ID and tailored experiences.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy", 0) == 1),
                new TweakItem("disable-consumer", "Privacy & Edge", "Block Promoted Store Stubs", "Sets DisableWindowsConsumerFeatures=1.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 0) == 1),
                new TweakItem("disable-getstarted", "Privacy & Edge", "Disable Windows Tips / Get Started", "Sets CloudContent\\DisableGetStarted=1 so Get Started never launches and closes immediately.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableGetStarted", 0) == 1),
                new TweakItem("disable-lockscreen-ads", "Privacy & Edge", "Disable Lock Screen Ads & Tips", "Turns off Spotlight promotions and third-party suggestions.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsSpotlightFeatures", 0) == 1),
                new TweakItem("disable-activity-history", "Privacy & Edge", "Disable Activity History & Sync", "Stops Windows Activity History logging and cloud sync.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 1) == 0),
                new TweakItem("disable-bing-search", "Privacy & Edge", "Disable Start Menu Web Search", "Keeps Start search strictly local.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 0) == 1),
                new TweakItem("disable-copilot", "Privacy & Edge", "Disable Windows Copilot Policy", "Turns off Windows Copilot sidebar policy.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 0) == 1),
                new TweakItem("disable-location", "Privacy & Edge", "Disable Location Services", "Disables geolocation policy for Windows and Store apps.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", "DisableLocation", 0) == 1),
                new TweakItem("delivery-opt-lan", "Privacy & Edge", "Limit Update P2P to Local LAN", "Stops internet upload sharing via Delivery Optimization.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 3) == 1),
                new TweakItem("disable-remote-assist", "Privacy & Edge", "Disable Remote Assistance", "Blocks unsolicited Remote Assistance invitation sessions.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "fAllowToGetHelp", 1) == 0),
                new TweakItem("disable-bg-apps", "Privacy & Edge", "Restrict Background Store Apps (Safe)", "Uses per-user toggle (safe for Settings & Windows Update).", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 0) == 1),
                new TweakItem("edge-quiet", "Privacy & Edge", "Edge Quiet Policies", "Disables Startup Boost, Background Mode, Sidebar & First-Run.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 1) == 0),
                new TweakItem("disable-gamedvr", "Power & Performance", "Disable Game DVR Background Capture", "Stops silent background clip recording.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 1) == 0),
                new TweakItem("disable-hibernation", "Power & Performance", "Disable Hibernation", "Removes hiberfil.sys and disables Fast Startup hibernation.", ReadDword(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled", 1) == 0),
                new TweakItem("disable-sysmain", "Power & Performance", "Disable SysMain (Superfetch)", "Sets SysMain service to Disabled.", ReadDword(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SysMain", "Start", 2) == 4),
                new TweakItem("defender-low-cpu", "Power & Performance", "Cap Defender Idle Scan CPU (25%)", "Keeps Defender 100% active while capping background scan CPU.", ReadDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender\Scan", "AvgCPULoadFactor", 50) == 25),
                new TweakItem("clipboard-history", "Power & Performance", "Clipboard History (Win + V)", "Enables Windows clipboard history.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Clipboard", "EnableClipboardHistory", 0) == 1),
                new TweakItem("storage-sense", "Power & Performance", "Storage Sense (1-Day Cleanup)", "Automatically clears temp files.", ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy", "01", 0) == 1)
            };
        }

        public static (bool Ok, string? Error) ApplyTweak(string id, bool enable)
        {
            try
            {
                switch (id)
                {
                    case "dark-mode":
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", enable ? 0 : 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", enable ? 0 : 1, RegistryValueKind.DWord);
                        BroadcastSettingChange("ImmersiveColorSet");
                        break;
                case "file-ext":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "hidden-files":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Hidden", enable ? 1 : 2, RegistryValueKind.DWord);
                    break;
                case "launch-this-pc":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "LaunchTo", enable ? 1 : 2, RegistryValueKind.DWord);
                    break;
                case "classic-menu":
                    if (enable) Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", "", RegistryValueKind.String);
                    else { try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", false); } catch { } }
                    break;
                case "end-task":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings", "TaskbarEndTask", enable ? 1 : 0, RegistryValueKind.DWord);
                    break;
                case "hide-widgets":
                    try { Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", enable ? 0 : 1, RegistryValueKind.DWord); } catch { }
                    if (enable) Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, RegistryValueKind.DWord);
                    else
                    {
                        try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableGetStarted", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableSoftLanding", false); } catch { }
            try { Registry.CurrentUser.OpenSubKey(@"Software\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableWindowsSpotlightWindowsWelcomeExperience", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Dsh", true)?.DeleteValue("AllowNewsAndInterests", false); } catch { }
                        try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Dsh", false); } catch { }
                    }
                    break;
                case "taskbar-left":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAl", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "disable-telemetry":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "MaxTelemetryAllowed", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, RegistryValueKind.DWord);
                    }
                    else
                    {
                        try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", true)?.DeleteValue("AllowTelemetry", false); } catch { }
                        try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", false); } catch { }
                        try
                        {
                            using (var dc = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", true))
                            {
                                dc?.DeleteValue("AllowTelemetry", false);
                                dc?.DeleteValue("MaxTelemetryAllowed", false);
                            }
                        }
                        catch { }
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 1, RegistryValueKind.DWord);
                    }
                    break;
                case "disable-ads":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData", 1, RegistryValueKind.DWord);
                    }
                    else
                    {
                        try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", false); } catch { }
                        try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableTailoredExperiencesWithDiagnosticData", false); } catch { }
                    }
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", enable ? 0 : 1, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "disable-consumer":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding", 1, RegistryValueKind.DWord);
                    }
                    else
                    {
                        using (var cc = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true))
                        {
                            cc?.DeleteValue("DisableWindowsConsumerFeatures", false);
                            cc?.DeleteValue("DisableSoftLanding", false);
                        }
                    }
                    break;
                case "disable-getstarted":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableGetStarted", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\CloudContent", "DisableWindowsSpotlightWindowsWelcomeExperience", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-310093Enabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, RegistryValueKind.DWord);
                    }
                    else
                    {
                        try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableGetStarted", false); } catch { }
                        try { Registry.CurrentUser.OpenSubKey(@"Software\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableWindowsSpotlightWindowsWelcomeExperience", false); } catch { }
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-310093Enabled", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 1, RegistryValueKind.DWord);
                    }
                    break;
                case "disable-bing-search":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, RegistryValueKind.DWord);
                    }
                    else
                    {
                        try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\Explorer", true)?.DeleteValue("DisableSearchBoxSuggestions", false); } catch { }
                        try { Registry.CurrentUser.OpenSubKey(@"Software\Policies\Microsoft\Windows\Explorer", true)?.DeleteValue("DisableSearchBoxSuggestions", false); } catch { }
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 1, RegistryValueKind.DWord);
                    }
                    break;
                case "disable-copilot":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, RegistryValueKind.DWord);
                    }
                    else
                    {
                        try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", false); } catch { }
                        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Policies\Microsoft\Windows\WindowsCopilot", false); } catch { }
                    }
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "disable-bg-apps":
                    // Safe per-user only — never write HKLM AppPrivacy\LetAppsRunInBackground=2
                    try
                    {
                        using (var ap = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", true))
                        {
                            if (ap != null && ap.GetValue("LetAppsRunInBackground") is int v && v == 2)
                                ap.DeleteValue("LetAppsRunInBackground", false);
                        }
                    }
                    catch { }
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", enable ? 1 : 0, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "edge-quiet":
                    if (enable)
                    {
                        string ek = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge";
                        Registry.SetValue(ek, "StartupBoostEnabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(ek, "BackgroundModeEnabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(ek, "HubsSidebarEnabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(ek, "EdgeShoppingAssistantEnabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(ek, "HideFirstRunExperience", 1, RegistryValueKind.DWord);
                        Registry.SetValue(ek, "AutoImportAtFirstRun", 4, RegistryValueKind.DWord);
                        Registry.SetValue(ek, "ShowRecommendationsEnabled", 0, RegistryValueKind.DWord);
                        Registry.SetValue(ek, "PromotionalTabsEnabled", 0, RegistryValueKind.DWord);
                    }
                    else { try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Edge", false); } catch { } }
                    break;
                case "disable-gamedvr":
                    if (enable) Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, RegistryValueKind.DWord);
                    else { try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\GameDVR", false); } catch { } }
                    Registry.SetValue(@"HKEY_CURRENT_USER\System\GameConfigStore", "GameDVR_Enabled", enable ? 0 : 1, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "disable-hibernation":
                    Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled", enable ? 0 : 1, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabledDefault", enable ? 0 : 1, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", enable ? 0 : 1, RegistryValueKind.DWord);
                    RunProcess("powercfg.exe", enable ? "/hibernate off" : "/hibernate on", 10000);
                    break;
                case "disable-sysmain":
                    Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SysMain", "Start", enable ? 4 : 2, RegistryValueKind.DWord);
                    RunProcess("sc.exe", enable ? "stop SysMain" : "start SysMain", 8000);
                    break;
                case "clipboard-history":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Clipboard", "EnableClipboardHistory", enable ? 1 : 0, RegistryValueKind.DWord);
                    break;
                case "storage-sense":
                    if (!enable)
                    {
                        try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\StorageSense", false); } catch { }
                    }
                    const string ssKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy";
                    Registry.SetValue(ssKey, "01", enable ? 1 : 0, RegistryValueKind.DWord);
                    Registry.SetValue(ssKey, "2048", enable ? 1 : 0, RegistryValueKind.DWord);
                    Registry.SetValue(ssKey, "04", enable ? 1 : 0, RegistryValueKind.DWord);
                    Registry.SetValue(ssKey, "08", enable ? 1 : 0, RegistryValueKind.DWord);
                    Registry.SetValue(ssKey, "256", enable ? 1 : 0, RegistryValueKind.DWord);
                    break;
                case "compact-explorer":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "UseCompactMode", enable ? 1 : 0, RegistryValueKind.DWord);
                    break;
                case "hide-taskbar-search":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "hide-task-view":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowTaskViewButton", enable ? 0 : 1, RegistryValueKind.DWord);
                    break;
                case "disable-transparency":
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", enable ? 0 : 1, RegistryValueKind.DWord);
                    BroadcastSettingChange("ImmersiveColorSet");
                    break;
                case "disable-activity-history":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0, RegistryValueKind.DWord);
                    }
                    else
                    {
                        using (var sk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System", true))
                        {
                            sk?.DeleteValue("EnableActivityFeed", false);
                            sk?.DeleteValue("PublishUserActivities", false);
                            sk?.DeleteValue("UploadUserActivities", false);
                        }
                    }
                    break;
                case "disable-lockscreen-ads":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsSpotlightFeatures", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableThirdPartySuggestions", 1, RegistryValueKind.DWord);
                    }
                    else
                    {
                        using (var cc = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true))
                        {
                            cc?.DeleteValue("DisableWindowsSpotlightFeatures", false);
                            cc?.DeleteValue("DisableThirdPartySuggestions", false);
                        }
                    }
                    break;
                case "delivery-opt-lan":
                    if (enable) Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 1, RegistryValueKind.DWord);
                    else { try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", false); } catch { } }
                    break;
                case "disable-remote-assist":
                    if (enable) Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "fAllowToGetHelp", 0, RegistryValueKind.DWord);
                    else { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", true)?.DeleteValue("fAllowToGetHelp", false); }
                    break;
                case "disable-location":
                    if (enable)
                    {
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", "DisableLocation", 1, RegistryValueKind.DWord);
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Deny", RegistryValueKind.String);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Deny", RegistryValueKind.String);
                    }
                    else
                    {
                        try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableGetStarted", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableSoftLanding", false); } catch { }
            try { Registry.CurrentUser.OpenSubKey(@"Software\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableWindowsSpotlightWindowsWelcomeExperience", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Dsh", true)?.DeleteValue("AllowNewsAndInterests", false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Dsh", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", true)?.DeleteValue("AllowTelemetry", false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", false); } catch { }
                        Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Allow", RegistryValueKind.String);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Allow", RegistryValueKind.String);
                    }
                    break;
                case "defender-low-cpu":
                    if (enable) Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender\Scan", "AvgCPULoadFactor", 25, RegistryValueKind.DWord);
                    else { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows Defender\Scan", true)?.DeleteValue("AvgCPULoadFactor", false); }
                    break;
                }
                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static void CleanupOldSelfUpdateBinary()
        {
            try
            {
                string oldPath = Path.Combine(InstallDir, "ProjectZeroControl.exe.old");
                if (File.Exists(oldPath)) { ClearReadOnly(oldPath); File.Delete(oldPath); }
            }
            catch { }
        }

        private static bool SubKeyExists(RegistryKey root, string subKey)
        {
            try
            {
                using (var key = root.OpenSubKey(subKey))
                {
                    return key != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string? ResolveWingetPath()
        {
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                foreach (var dir in pathEnv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = dir.Trim().Trim('"');
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    string candidate = Path.Combine(trimmed, "winget.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }

            try
            {
                string localApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
                if (File.Exists(localApps)) return localApps;
            }
            catch { }

            return null;
        }

        public static Task<string> RepairSettingsAppAsync() => Task.Run(() =>
        {
            try
            {
                using (var ap = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", true))
                {
                    ap?.DeleteValue("LetAppsRunInBackground", false);
                }
            }
            catch { }
            RunProcess("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Get-AppxPackage windows.immersivecontrolpanel | Reset-AppxPackage\"", 20000);
            return "Cleared legacy AppPrivacy background policy and reset the Windows Settings app.";
        });

        public static HashSet<string> DetectInstalledStarterApps()
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var displayRules = new (string Id, string[] Needles)[]
            {
                ("Brave.Brave", new[] { "brave" }),
                ("Mozilla.Firefox", new[] { "mozilla firefox" }),
                ("7zip.7zip", new[] { "7-zip" }),
                ("VideoLAN.VLC", new[] { "vlc media player" }),
                ("Valve.Steam", new[] { "steam" }),
                ("Discord.Discord", new[] { "discord" }),
                ("Notepad++.Notepad++", new[] { "notepad++" }),
                ("Microsoft.PowerToys", new[] { "powertoys" }),
                ("voidtools.Everything", new[] { "everything" }),
                ("Microsoft.VisualStudioCode", new[] { "visual studio code" }),
                ("ShareX.ShareX", new[] { "sharex" }),
                ("Obsidian.Obsidian", new[] { "obsidian" }),
                ("OBSProject.OBSStudio", new[] { "obs studio" }),
                ("RARLab.WinRAR", new[] { "winrar" }),
                ("Google.Chrome", new[] { "google chrome" })
            };

            var uninstallRoots = new (RegistryKey Hive, string Path)[]
            {
                (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall")
            };

            foreach (var (hive, path) in uninstallRoots)
            {
                try
                {
                    using (var root = hive.OpenSubKey(path))
                    {
                        if (root == null) continue;
                        foreach (var subName in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (var sub = root.OpenSubKey(subName))
                                {
                                    var name = sub?.GetValue("DisplayName") as string;
                                    if (string.IsNullOrWhiteSpace(name)) continue;
                                    foreach (var rule in displayRules)
                                    {
                                        if (found.Contains(rule.Id)) continue;
                                        foreach (var needle in rule.Needles)
                                        {
                                            if (rule.Id == "Valve.Steam")
                                            {
                                                if (string.Equals(name!.Trim(), "Steam", StringComparison.OrdinalIgnoreCase))
                                                    found.Add(rule.Id);
                                            }
                                            else if (rule.Id == "voidtools.Everything")
                                            {
                                                string trimmed = name!.Trim();
                                                if (trimmed.Equals("Everything", StringComparison.OrdinalIgnoreCase) ||
                                                    trimmed.StartsWith("Everything ", StringComparison.OrdinalIgnoreCase))
                                                    found.Add(rule.Id);
                                            }
                                            else if (name!.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                                            {
                                                found.Add(rule.Id);
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            string pf = ProgramFilesDir;
            string pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var pathChecks = new (string Id, string[] Paths)[]
            {
                ("Brave.Brave", new[] { Path.Combine(pf, @"BraveSoftware\Brave-Browser\Application\brave.exe"), Path.Combine(local, @"BraveSoftware\Brave-Browser\Application\brave.exe") }),
                ("Mozilla.Firefox", new[] { Path.Combine(pf, @"Mozilla Firefox\firefox.exe"), Path.Combine(pfx86, @"Mozilla Firefox\firefox.exe") }),
                ("7zip.7zip", new[] { Path.Combine(pf, @"7-Zip\7zFM.exe"), Path.Combine(pfx86, @"7-Zip\7zFM.exe") }),
                ("VideoLAN.VLC", new[] { Path.Combine(pf, @"VideoLAN\VLC\vlc.exe"), Path.Combine(pfx86, @"VideoLAN\VLC\vlc.exe") }),
                ("Valve.Steam", new[] { Path.Combine(pfx86, @"Steam\steam.exe"), Path.Combine(pf, @"Steam\steam.exe") }),
                ("Discord.Discord", new[] { Path.Combine(local, @"Discord\Update.exe") }),
                ("Notepad++.Notepad++", new[] { Path.Combine(pf, @"Notepad++\notepad++.exe"), Path.Combine(pfx86, @"Notepad++\notepad++.exe") }),
                ("Microsoft.PowerToys", new[] { Path.Combine(pf, @"PowerToys\PowerToys.exe"), Path.Combine(local, @"PowerToys\PowerToys.exe") }),
                ("voidtools.Everything", new[] { Path.Combine(pf, @"Everything\Everything.exe"), Path.Combine(pfx86, @"Everything\Everything.exe") }),
                ("Microsoft.VisualStudioCode", new[] { Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"), Path.Combine(pf, @"Microsoft VS Code\Code.exe") }),
                ("ShareX.ShareX", new[] { Path.Combine(pf, @"ShareX\ShareX.exe") }),
                ("Obsidian.Obsidian", new[] { Path.Combine(local, @"Obsidian\Obsidian.exe"), Path.Combine(pf, @"Obsidian\Obsidian.exe") }),
                ("OBSProject.OBSStudio", new[] { Path.Combine(pf, @"obs-studio\bin\64bit\obs64.exe") }),
                ("RARLab.WinRAR", new[] { Path.Combine(pf, @"WinRAR\WinRAR.exe"), Path.Combine(pfx86, @"WinRAR\WinRAR.exe") }),
                ("Google.Chrome", new[] { Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"), Path.Combine(pfx86, @"Google\Chrome\Application\chrome.exe") })
            };

            foreach (var (id, paths) in pathChecks)
            {
                if (found.Contains(id)) continue;
                foreach (var p in paths)
                {
                    if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                    {
                        found.Add(id);
                        break;
                    }
                }
            }

            return found;
        }

        private static readonly System.Text.RegularExpressions.Regex WingetByteRatioRegex =
            new System.Text.RegularExpressions.Regex(
                @"(\d+(?:[.,]\d+)?)\s*(B|KB|MB|GB)\s*/\s*(\d+(?:[.,]\d+)?)\s*(B|KB|MB|GB)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        private static double UnitMultiplier(string unit)
        {
            switch (unit.ToUpperInvariant())
            {
                case "GB": return 1024.0 * 1024.0 * 1024.0;
                case "MB": return 1024.0 * 1024.0;
                case "KB": return 1024.0;
                default: return 1.0;
            }
        }

        private static bool TryExtractWingetDownloadProgress(string text, out int pct, out string? sizeLabel)
        {
            pct = 0;
            sizeLabel = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var m = WingetByteRatioRegex.Match(text);
            if (m.Success)
            {
                string curRaw = m.Groups[1].Value.Replace(',', '.');
                string curUnit = m.Groups[2].Value.ToUpperInvariant();
                string totRaw = m.Groups[3].Value.Replace(',', '.');
                string totUnit = m.Groups[4].Value.ToUpperInvariant();
                if (double.TryParse(curRaw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double curVal) &&
                    double.TryParse(totRaw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double totVal) &&
                    totVal > 0)
                {
                    double curBytes = curVal * UnitMultiplier(curUnit);
                    double totBytes = totVal * UnitMultiplier(totUnit);
                    pct = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * curBytes / totBytes)));
                    sizeLabel = $"{m.Groups[1].Value} {curUnit} / {m.Groups[3].Value} {totUnit}";
                    return true;
                }
            }

            int idx = text.IndexOf('%');
            if (idx <= 0) return false;
            int start = idx - 1;
            while (start >= 0 && char.IsDigit(text[start])) start--;
            start++;
            if (start >= idx) return false;
            if (int.TryParse(text.Substring(start, idx - start), out int val))
            {
                pct = Math.Max(0, Math.Min(100, val));
                return true;
            }
            return false;
        }

        private static void KillProcessTree(Process process)
        {
            try
            {
                int pid = process.Id;
                string tk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\taskkill.exe");
                if (!File.Exists(tk)) tk = "taskkill.exe";
                using (var killer = new Process())
                {
                    killer.StartInfo = new ProcessStartInfo
                    {
                        FileName = tk,
                        Arguments = $"/PID {pid} /T /F",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    killer.Start();
                    killer.WaitForExit(4000);
                }
            }
            catch { }
            try { if (!process.HasExited) process.Kill(); } catch { }
        }

        private static void UpdateWingetProgressFromLine(
            string line,
            string appName,
            ref double curSliceFrac,
            ref string lastPhase,
            ref bool inSilentInstall,
            double sliceStart,
            double sliceEnd,
            int indexOneBased,
            int totalApps,
            Action<int, string, string> reportProgress)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            string low = line.ToLowerInvariant();
            double nextFrac = curSliceFrac;

            if (low.Contains("found ") && curSliceFrac < 0.15)
            {
                nextFrac = 0.15;
                lastPhase = $"Found {appName} — preparing download...";
            }
            else if (TryExtractWingetDownloadProgress(line, out int subPct, out string? sizeLabel))
            {
                nextFrac = Math.Max(curSliceFrac, 0.18 + 0.54 * (subPct / 100.0));
                lastPhase = sizeLabel != null
                    ? $"Downloading {appName} ({subPct}% · {sizeLabel})..."
                    : $"Downloading {appName} ({subPct}%)...";
            }
            else if (low.Contains("downloading"))
            {
                nextFrac = Math.Max(curSliceFrac, Math.Min(0.64, curSliceFrac + 0.06));
                lastPhase = $"Downloading {appName}...";
            }
            else if (low.Contains("verified installer hash"))
            {
                nextFrac = Math.Max(curSliceFrac, 0.75);
                lastPhase = $"Verified installer hash for {appName}...";
            }
            else if (low.Contains("starting package install"))
            {
                inSilentInstall = true;
                nextFrac = Math.Max(curSliceFrac, 0.82);
                lastPhase = $"Installing {appName} silently...";
            }
            else if (low.Contains("successfully installed") || low.Contains("no available upgrade"))
            {
                inSilentInstall = true;
                nextFrac = Math.Max(curSliceFrac, 0.98);
                lastPhase = $"{appName} installed.";
            }
            else
            {
                return;
            }

            curSliceFrac = Math.Max(curSliceFrac, nextFrac);
            int pct = (int)Math.Round(sliceStart + (sliceEnd - sliceStart) * curSliceFrac);
            reportProgress(pct, $"Installing {indexOneBased} of {totalApps} · {appName}...", lastPhase);
        }

        private static void RunWingetSourceUpdateWithProgress(string wingetPath, Action<int, string, string> reportProgress, CancellationToken ct)
        {
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo
                    {
                        FileName = wingetPath,
                        Arguments = "source update --name winget --disable-interactivity",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    p.Start();
                    _ = p.StandardOutput.ReadToEndAsync();
                    _ = p.StandardError.ReadToEndAsync();

                    var deadline = DateTime.UtcNow.AddSeconds(60);
                    var lastTick = DateTime.UtcNow;
                    int tickPct = 6;
                    while (!p.WaitForExit(250))
                    {
                        if (ct.IsCancellationRequested || DateTime.UtcNow > deadline)
                        {
                            KillProcessTree(p);
                            break;
                        }
                        if (tickPct < 9 && (DateTime.UtcNow - lastTick).TotalSeconds >= 2.5)
                        {
                            lastTick = DateTime.UtcNow;
                            tickPct++;
                            reportProgress(tickPct, "Updating Winget catalog...", "Refreshing Microsoft Winget package source...");
                        }
                    }
                }
            }
            catch { }
        }

        private static int RunSingleWingetInstallWithProgress(
            string wingetPath,
            string id,
            string name,
            double sliceStart,
            double sliceEnd,
            int indexOneBased,
            int totalApps,
            Action<int, string, string> reportProgress,
            CancellationToken ct)
        {
            using (var p = new Process())
            {
                p.StartInfo = new ProcessStartInfo
                {
                    FileName = wingetPath,
                    Arguments = $"install --id \"{id}\" --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                p.Start();

                var progressLock = new object();
                double curSliceFrac = 0.05;
                DateTime lastProgressUpdateUtc = DateTime.UtcNow;
                bool inSilentInstall = false;
                string lastPhase = $"Downloading {name} package manifest...";

                var outReaderTask = Task.Run(() =>
                {
                    try
                    {
                        var buf = new char[256];
                        var line = new StringBuilder();
                        int n;
                        while ((n = p.StandardOutput.Read(buf, 0, buf.Length)) > 0)
                        {
                            for (int k = 0; k < n; k++)
                            {
                                char ch = buf[k];
                                if (ch == '\r' || ch == '\n')
                                {
                                    if (line.Length > 0)
                                    {
                                        string segment = line.ToString().Trim();
                                        line.Clear();
                                        lock (progressLock)
                                        {
                                            double prev = curSliceFrac;
                                            UpdateWingetProgressFromLine(segment, name, ref curSliceFrac, ref lastPhase, ref inSilentInstall, sliceStart, sliceEnd, indexOneBased, totalApps, reportProgress);
                                            if (curSliceFrac > prev) lastProgressUpdateUtc = DateTime.UtcNow;
                                        }
                                    }
                                }
                                else
                                {
                                    line.Append(ch);
                                }
                            }
                        }
                        if (line.Length > 0)
                        {
                            string segment = line.ToString().Trim();
                            lock (progressLock)
                            {
                                double prev = curSliceFrac;
                                UpdateWingetProgressFromLine(segment, name, ref curSliceFrac, ref lastPhase, ref inSilentInstall, sliceStart, sliceEnd, indexOneBased, totalApps, reportProgress);
                                if (curSliceFrac > prev) lastProgressUpdateUtc = DateTime.UtcNow;
                            }
                        }
                    }
                    catch { }
                });
                var errTask = p.StandardError.ReadToEndAsync();

                var deadline = DateTime.UtcNow.AddMinutes(5);
                while (!p.WaitForExit(250))
                {
                    if (ct.IsCancellationRequested || DateTime.UtcNow > deadline)
                    {
                        KillProcessTree(p);
                        break;
                    }

                    int pctTick = -1;
                    string phaseCopy = string.Empty;
                    lock (progressLock)
                    {
                        if ((DateTime.UtcNow - lastProgressUpdateUtc).TotalSeconds >= 3.5)
                        {
                            double cap = inSilentInstall ? 0.95 : 0.70;
                            if (curSliceFrac < cap)
                            {
                                lastProgressUpdateUtc = DateTime.UtcNow;
                                curSliceFrac = Math.Min(cap, curSliceFrac + (inSilentInstall ? 0.025 : 0.04));
                                pctTick = (int)Math.Round(sliceStart + (sliceEnd - sliceStart) * curSliceFrac);
                                phaseCopy = lastPhase;
                            }
                        }
                    }
                    if (pctTick >= 0)
                    {
                        reportProgress(pctTick, $"Installing {indexOneBased} of {totalApps} · {name}...", phaseCopy);
                    }
                }

                try { outReaderTask.Wait(1000); } catch { }
                try { errTask.Wait(500); } catch { }
                return p.HasExited ? p.ExitCode : -1;
            }
        }

        public static Task<(int Succeeded, int Total, bool Cancelled, string Summary)> InstallWingetAppsAsync(
            IReadOnlyList<(string Id, string Name)> apps,
            Action<int, string, string> reportProgress,
            CancellationToken ct) => Task.Run(() =>
        {
            if (apps == null || apps.Count == 0)
            {
                return (0, 0, false, "No apps selected.");
            }

            string? wingetPath = ResolveWingetPath();
            if (string.IsNullOrEmpty(wingetPath))
            {
                const string missing = "Microsoft Winget (App Installer) was not found on this PC. Install App Installer from Microsoft Store first.";
                reportProgress(100, "Winget not found", missing);
                return (0, apps.Count, false, missing);
            }

            reportProgress(6, "Updating Winget catalog...", "Refreshing Microsoft Winget package source...");
            RunWingetSourceUpdateWithProgress(wingetPath!, reportProgress, ct);
            if (ct.IsCancellationRequested)
            {
                return (0, apps.Count, true, $"Cancelled before installing apps.");
            }

            int ok = 0;
            for (int i = 0; i < apps.Count; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    return (ok, apps.Count, true, $"Cancelled after {ok} of {apps.Count} app(s).");
                }

                var (id, name) = apps[i];
                double sliceStart = 10.0 + (88.0 * i / apps.Count);
                double sliceEnd = 10.0 + (88.0 * (i + 1) / apps.Count);
                int pctStart = (int)Math.Round(sliceStart);
                reportProgress(pctStart, $"Installing {i + 1} of {apps.Count} · {name}...", $"Downloading and installing {id} via Microsoft Winget...");
                int code = RunSingleWingetInstallWithProgress(wingetPath!, id, name, sliceStart, sliceEnd, i + 1, apps.Count, reportProgress, ct);
                if (ct.IsCancellationRequested)
                {
                    return (ok, apps.Count, true, $"Cancelled after {ok} of {apps.Count} app(s).");
                }
                if (code == 0 || code == unchecked((int)0x8A15002B)) ok++;
                int pctDone = (int)Math.Round(sliceEnd);
                reportProgress(pctDone, $"{name} {(code == 0 || code == unchecked((int)0x8A15002B) ? "installed" : "skipped")}", $"Completed {i + 1} of {apps.Count} starter app(s).");
            }

            string summary = ok == apps.Count
                ? $"Installed {ok} of {apps.Count} starter app(s) cleanly."
                : $"Completed {ok} of {apps.Count} starter app(s). Some packages may require internet or retry.";
            reportProgress(100, ok == apps.Count ? "All starter apps installed" : "Finished with warnings", summary);
            return (ok, apps.Count, false, summary);
        }, ct);

        public static Task<string> InstallWingetAppsAsync(IReadOnlyList<string> ids, Action<string> log) => Task.Run(async () =>
        {
            var items = ids.Select(id => (id, id)).ToList();
            var res = await InstallWingetAppsAsync(items, (_, head, _) => log(head), CancellationToken.None).ConfigureAwait(false);
            return res.Summary;
        });

        public static void RestoreAllDefaults()
        {
            string script = Path.Combine(InstallDir, "Restore-Defaults.ps1");
            if (!File.Exists(script)) script = Path.Combine(SetupDir, "Restore-Defaults.ps1");
            if (File.Exists(script))
            {
                RunProcess("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"", 30000);
            }
            // Clear Group Policies that override ConsentStore (camera, mic, location) and other optional policies
            try
            {
                using (var ap = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", true))
                {
                    ap?.DeleteValue("LetAppsAccessCamera", false);
                    ap?.DeleteValue("LetAppsAccessMicrophone", false);
                    ap?.DeleteValue("LetAppsRunInBackground", false);
                }
            }
            catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableGetStarted", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableSoftLanding", false); } catch { }
            try { Registry.CurrentUser.OpenSubKey(@"Software\Policies\Microsoft\Windows\CloudContent", true)?.DeleteValue("DisableWindowsSpotlightWindowsWelcomeExperience", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Dsh", true)?.DeleteValue("AllowNewsAndInterests", false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Dsh", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", true)?.DeleteValue("AllowTelemetry", false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", false); } catch { }
            try
            {
                using (var sys = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System", true))
                {
                    sys?.DeleteValue("EnableActivityFeed", false);
                    sys?.DeleteValue("PublishUserActivities", false);
                    sys?.DeleteValue("UploadUserActivities", false);
                }
            }
            catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", true)?.DeleteValue("fAllowToGetHelp", false); } catch { }
            try { Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\PolicyManager\current\device\Start", true)?.DeleteValue("ConfigureStartPins", false); } catch { }
            foreach (var cap in new[] { "location", "webcam", "microphone" })
            {
                try { Registry.SetValue($@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{cap}", "Value", "Allow", RegistryValueKind.String); } catch { }
                try { Registry.SetValue($@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{cap}", "Value", "Allow", RegistryValueKind.String); } catch { }
            }
            try { Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\edgeupdate", true)?.SetValue("Start", 2, RegistryValueKind.DWord); } catch { }
            // Always run full stock icon & cache restoration (cleans HKLM/HKCU CLSIDs, ProgIDs, shortcuts, and unlocked cache DBs)
            RestoreStockIcons();
            foreach (var t in LoadLiveTweaks())
            {
                if (t.Category != "Appearance & Explorer") ApplyTweak(t.Id, false);
            }
        }

        public static List<StarterAppChoice> GetStarterApps() => new List<StarterAppChoice>
        {
            new StarterAppChoice("Brave.Brave", "Brave", "Privacy browser"),
            new StarterAppChoice("Mozilla.Firefox", "Firefox", "Open-source browser"),
            new StarterAppChoice("7zip.7zip", "7-Zip", "Fast archive tool"),
            new StarterAppChoice("VideoLAN.VLC", "VLC", "Universal media player"),
            new StarterAppChoice("Valve.Steam", "Steam", "PC game launcher"),
            new StarterAppChoice("Discord.Discord", "Discord", "Voice & chat"),
            new StarterAppChoice("Notepad++.Notepad++", "Notepad++", "Lightweight editor"),
            new StarterAppChoice("Microsoft.PowerToys", "PowerToys", "Windows utilities"),
            new StarterAppChoice("voidtools.Everything", "Everything", "Instant file search"),
            new StarterAppChoice("Microsoft.VisualStudioCode", "VS Code", "Code editor"),
            new StarterAppChoice("ShareX.ShareX", "ShareX", "Screenshots & capture"),
            new StarterAppChoice("Obsidian.Obsidian", "Obsidian", "Local markdown notes"),
            new StarterAppChoice("OBSProject.OBSStudio", "OBS Studio", "Recording & streaming"),
            new StarterAppChoice("RARLab.WinRAR", "WinRAR", "RAR & ZIP archiver"),
            new StarterAppChoice("Google.Chrome", "Google Chrome", "Web browser")
        };

        private static byte[] TintIcoBytes(byte[] icoBytes, double targetHue, double targetSat)
        {
            if (icoBytes.Length < 6) return icoBytes;
            ushort count = BitConverter.ToUInt16(icoBytes, 4);
            if (count == 0 || icoBytes.Length < 6 + count * 16) return icoBytes;

            var entries = new (byte[] Header16, byte[] Payload)[count];
            for (int i = 0; i < count; i++)
            {
                int off = 6 + i * 16;
                var hdr = new byte[16];
                Array.Copy(icoBytes, off, hdr, 0, 16);
                uint sz = BitConverter.ToUInt32(hdr, 8);
                uint pOff = BitConverter.ToUInt32(hdr, 12);
                if ((ulong)pOff + sz > (ulong)icoBytes.Length || sz > int.MaxValue) return icoBytes;
                var payload = new byte[sz];
                Array.Copy(icoBytes, (int)pOff, payload, 0, (int)sz);
                if (payload.Length > 8 && payload[0] == 137 && payload[1] == 80 && payload[2] == 78 && payload[3] == 71)
                {
                    payload = TintPngFrameWpf(payload, targetHue, targetSat) ?? payload;
                }
                entries[i] = (hdr, payload);
            }

            using (var ms = new MemoryStream(icoBytes.Length + 4096))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write(count);
                uint next = (uint)(6 + count * 16);
                foreach (var e in entries)
                {
                    Array.Copy(BitConverter.GetBytes((uint)e.Payload.Length), 0, e.Header16, 8, 4);
                    Array.Copy(BitConverter.GetBytes(next), 0, e.Header16, 12, 4);
                    bw.Write(e.Header16);
                    next += (uint)e.Payload.Length;
                }
                foreach (var e in entries) bw.Write(e.Payload);
                return ms.ToArray();
            }
        }

        private static byte[]? TintPngFrameWpf(byte[] pngBytes, double targetHue, double targetSat)
        {
            try
            {
                using (var inMs = new MemoryStream(pngBytes))
                {
                    var dec = new PngBitmapDecoder(inMs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var frame = dec.Frames[0];
                    var conv = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                    int w = conv.PixelWidth;
                    int h = conv.PixelHeight;
                    int stride = w * 4;
                    var px = new byte[h * stride];
                    conv.CopyPixels(px, stride, 0);

                    for (int i = 0; i + 3 < px.Length; i += 4)
                    {
                        byte a = px[i + 3];
                        if (a == 0) continue;
                        double rf = px[i + 2] / 255.0;
                        double gf = px[i + 1] / 255.0;
                        double bf = px[i] / 255.0;
                        double max = Math.Max(rf, Math.Max(gf, bf));
                        double min = Math.Min(rf, Math.Min(gf, bf));
                        double srcL = (max + min) * 0.5;

                        // Protect pure white chalk glyphs (L >= 0.90) and deep shadows (L <= 0.08)
                        double weight;
                        if (srcL >= 0.90 || srcL <= 0.08) continue;
                        if (srcL > 0.80) weight = (0.90 - srcL) / 0.10;
                        else if (srcL < 0.14) weight = (srcL - 0.08) / 0.06;
                        else weight = 1.0;

                        double delta = max - min;
                        double srcS = delta < 1e-6 ? 0.0 : (srcL > 0.5 ? delta / (2.0 - max - min) : delta / (max + min));

                        if (targetSat < 0.06)
                        {
                            double srcH = 0.0;
                            if (delta >= 1e-6)
                            {
                                if (Math.Abs(max - rf) < 1e-9) srcH = (gf - bf) / delta + (gf < bf ? 6.0 : 0.0);
                                else if (Math.Abs(max - gf) < 1e-9) srcH = (bf - rf) / delta + 2.0;
                                else srcH = (rf - gf) / delta + 4.0;
                                srcH = (srcH * 60.0) % 360.0;
                                if (srcH < 0) srcH += 360.0;
                            }
                            double monoS = srcS * (1.0 - 0.95 * weight);
                            HslToRgb(srcH, Clamp(monoS, 0.0, 1.0), srcL, out byte mr, out byte mg, out byte mb);
                            px[i] = mb;
                            px[i + 1] = mg;
                            px[i + 2] = mr;
                            continue;
                        }

                        double newSat;
                        if (srcS <= 0.45)
                        {
                            double metalSat = Clamp(0.16 + targetSat * 0.42, 0.14, 0.56);
                            newSat = srcS + (metalSat - srcS) * weight;
                        }
                        else
                        {
                            double accentSat = Clamp(0.55 + targetSat * 0.35, 0.50, 0.92);
                            newSat = srcS + (accentSat - srcS) * weight;
                        }

                        HslToRgb(targetHue, Clamp(newSat, 0.0, 1.0), srcL, out byte tr, out byte tg, out byte tb);
                        px[i] = tb;
                        px[i + 1] = tg;
                        px[i + 2] = tr;
                    }

                    var outBmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(outBmp));
                    using (var outMs = new MemoryStream())
                    {
                        enc.Save(outMs);
                        return outMs.ToArray();
                    }
                }
            }
            catch { return null; }
        }

        private static double Clamp(double v, double min, double max) =>
            v < min ? min : (v > max ? max : v);

        private static bool TryParseHexRgb(string hex, out double h, out double s)
        {
            h = 0; s = 0;
            if (string.IsNullOrWhiteSpace(hex) || hex.Equals("Default", StringComparison.OrdinalIgnoreCase)) return false;
            var clean = hex.Trim().TrimStart('#');
            if (clean.Length != 6 || !uint.TryParse(clean, NumberStyles.HexNumber, null, out uint rgb)) return false;
            double r = ((rgb >> 16) & 0xFF) / 255.0;
            double g = ((rgb >> 8) & 0xFF) / 255.0;
            double b = (rgb & 0xFF) / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            double l = (max + min) / 2.0;
            if (d < 1e-6) { h = 0; s = 0; return true; }
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = ((g - b) / d + (g < b ? 6 : 0)) * 60.0;
            else if (max == g) h = ((b - r) / d + 2) * 60.0;
            else h = ((r - g) / d + 4) * 60.0;
            return true;
        }

        private static void HslToRgb(double h, double s, double l, out byte r, out byte g, out byte b)
        {
            if (s <= 0.0001) { byte v = (byte)Math.Round(l * 255); r = g = b = v; return; }
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            double p = 2 * l - q;
            double hk = (h % 360.0) / 360.0;
            r = (byte)Math.Max(0, Math.Min(255, Math.Round(Hue2Rgb(p, q, hk + 1.0 / 3.0) * 255)));
            g = (byte)Math.Max(0, Math.Min(255, Math.Round(Hue2Rgb(p, q, hk) * 255)));
            b = (byte)Math.Max(0, Math.Min(255, Math.Round(Hue2Rgb(p, q, hk - 1.0 / 3.0) * 255)));
        }

        private static double Hue2Rgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2.0) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
            return p;
        }

        private static int ReadDword(string key, string name, int fallback)
        {
            try
            {
                object? v = Registry.GetValue(key, name, fallback);
                if (v is int i) return i;
            }
            catch { }
            return fallback;
        }

        private static int CompareVersions(string a, string b)
        {
            if (!Version.TryParse(NormalizeVer(a), out var va)) return 0;
            if (!Version.TryParse(NormalizeVer(b), out var vb)) return 1;
            return va.CompareTo(vb);
        }

        private static string NormalizeVer(string s)
        {
            var m = Regex.Match(s ?? "", @"(\d+\.\d+(?:\.\d+)?)");
            return m.Success ? m.Groups[1].Value : "0.0.0";
        }

        private static string MatchJsonString(string json, string key)
        {
            var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"");
            return m.Success ? m.Groups[1].Value : string.Empty;
        }

        private static string EscJson(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static void ReleaseComObjectSafe(object? obj)
        {
            try { if (obj != null && Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj); } catch { }
        }

        private static string? GetShortcutIcon(string lnkPath)
        {
            object? wsh = null;
            object? sc = null;
            try
            {
                var st = Type.GetTypeFromProgID("WScript.Shell");
                if (st == null) return null;
                wsh = Activator.CreateInstance(st);
                if (wsh == null) return null;
                sc = st.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, wsh, new object[] { lnkPath });
                if (sc == null) return null;
                return sc.GetType().InvokeMember("IconLocation", BindingFlags.GetProperty, null, sc, null) as string;
            }
            catch { return null; }
            finally
            {
                ReleaseComObjectSafe(sc);
                ReleaseComObjectSafe(wsh);
            }
        }

        private static void SetShortcutIcon(string lnkPath, string iconLoc)
        {
            object? wsh = null;
            object? sc = null;
            try
            {
                var st = Type.GetTypeFromProgID("WScript.Shell");
                if (st == null) return;
                wsh = Activator.CreateInstance(st);
                if (wsh == null) return;
                sc = st.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, wsh, new object[] { lnkPath });
                if (sc == null) return;
                sc.GetType().InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { iconLoc });
                sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            catch { }
            finally
            {
                ReleaseComObjectSafe(sc);
                ReleaseComObjectSafe(wsh);
            }
        }

        private static void CreateShortcut(string lnkPath, string target, string args, string? iconPath, string desc)
        {
            object? wsh = null;
            object? sc = null;
            try
            {
                var st = Type.GetTypeFromProgID("WScript.Shell");
                if (st == null) return;
                wsh = Activator.CreateInstance(st);
                if (wsh == null) return;
                sc = st.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, wsh, new object[] { lnkPath });
                if (sc == null) return;
                var t = sc.GetType();
                t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                if (!string.IsNullOrEmpty(args)) t.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args });
                if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath)) t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { iconPath + ",0" });
                t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            catch { }
            finally
            {
                ReleaseComObjectSafe(sc);
                ReleaseComObjectSafe(wsh);
            }
        }

        private static int RunProcess(string file, string args, int timeoutMs)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo
                {
                    FileName = file,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }))
                {
                    if (p == null) return -1;
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }
}
