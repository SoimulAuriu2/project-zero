using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZeroBuilder.Setup
{
    public static class SetupExecutor
    {
        public const string CompletedMarkerPath = @"C:\Windows\Setup\ProjectZero\.completed";
        public const string RebootingMarkerPath = @"C:\Windows\Setup\ProjectZero\.rebooting";
        public const string WingetQueuePath = @"C:\Windows\Setup\ProjectZero\winget-queue.txt";
        public const string ZeroAuraQueueId = "ProjectZero.ZeroAura";
        public const string ZeroAuraLatestApi = "https://api.github.com/repos/SoimulAuriu2/project-zero-aura/releases/latest";
        public const string ZeroAuraReleaseDownloadPrefix = "https://github.com/SoimulAuriu2/project-zero-aura/releases/download/";
        public const string ZeroAuraReleasesPage = "https://github.com/SoimulAuriu2/project-zero-aura/releases/latest";
        public const string UpdateProgressPrefix = "PZ_PROG|";

        public static bool ProbeWuaSearchSupport(out string error)
        {
            bool ok = false;
            string err = string.Empty;
            var t = new Thread(() =>
            {
                try
                {
                    var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                    if (sessionType == null)
                    {
                        err = "Microsoft.Update.Session COM ProgID is not registered.";
                        return;
                    }
                    object session = Activator.CreateInstance(sessionType)!;
                    object searcher = sessionType.InvokeMember("CreateUpdateSearcher", BindingFlags.InvokeMethod, null, session, null)!;
                    object? _ = searcher.GetType().InvokeMember(
                        "Search",
                        BindingFlags.InvokeMethod,
                        null,
                        searcher,
                        new object[] { "IsInstalled=0 and IsHidden=0 and BrowseOnly=0" });
                    ok = true;
                }
                catch (Exception ex)
                {
                    err = (ex.InnerException ?? ex).Message;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join(TimeSpan.FromSeconds(60));
            if (t.IsAlive && string.IsNullOrEmpty(err))
            {
                err = "Windows Update search probe timed out.";
            }
            error = err;
            return ok;
        }

        public static void TryClearRebootingMarker()
        {
            try { if (File.Exists(RebootingMarkerPath)) File.Delete(RebootingMarkerPath); } catch { }
        }

        public static void LaunchShellGuard(int parentPid)
        {
            try
            {
                string selfExe = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrWhiteSpace(selfExe) || !File.Exists(selfExe)) return;
                Process.Start(new ProcessStartInfo
                {
                    FileName = selfExe,
                    Arguments = $"--shell-guard={parentPid}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
            }
            catch { }
        }

        public static void RunShellGuard(int parentPid)
        {
            try
            {
                using (var parent = Process.GetProcessById(parentPid))
                {
                    parent.WaitForExit();
                }
            }
            catch (ArgumentException)
            {
                // Parent already exited before guard attached
            }
            catch { }

            try
            {
                if (File.Exists(RebootingMarkerPath))
                {
                    return;
                }

                EnsureExplorerShellRestored();

                if (!IsSetupAlreadyCompleted())
                {
                    try
                    {
                        const string logPath = @"C:\Windows\Setup\Scripts\ProjectZero-Apply.log";
                        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                        File.AppendAllText(
                            logPath,
                            $"[{DateTime.Now:HH:mm:ss}] [ShellGuard] ProjectZeroSetup exited unexpectedly before completion; restoring Windows Explorer.{Environment.NewLine}",
                            Encoding.UTF8);
                    }
                    catch { }
                }

                var explorers = Process.GetProcessesByName("explorer");
                int count = explorers.Length;
                foreach (var p in explorers) { try { p.Dispose(); } catch { } }
                if (count == 0)
                {
                    RestartExplorer();
                }
            }
            catch { }
        }

        public static bool TryParseUpdateProgressLine(
            string line,
            out int pct,
            out string headline,
            out string detail,
            out string btnLabel)
        {
            pct = 0;
            headline = string.Empty;
            detail = string.Empty;
            btnLabel = string.Empty;
            if (string.IsNullOrEmpty(line) || !line.StartsWith(UpdateProgressPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            string[] parts = line.Substring(UpdateProgressPrefix.Length).Split('|');
            if (parts.Length < 4) return false;
            if (!int.TryParse(parts[0], out pct)) return false;
            pct = Math.Max(0, Math.Min(100, pct));
            headline = parts[1];
            detail = parts[2];
            btnLabel = parts[3];
            return true;
        }

        private static string SanitizePipe(string? s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s!.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        public static bool IsSetupAlreadyCompleted() => File.Exists(CompletedMarkerPath);

        public static void RegisterStage2ResumeGuard()
        {
            try
            {
                const string setupExe = @"C:\Windows\Setup\ProjectZero\ProjectZeroSetup.exe";
                if (!File.Exists(setupExe)) return;
                Registry.SetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
                    "ProjectZeroStage2Resume",
                    "\"" + setupExe + "\"",
                    RegistryValueKind.String);
            }
            catch { }
        }

        public static void ClearStage2ResumeGuard()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", true))
                {
                    key?.DeleteValue("ProjectZeroStage2Resume", false);
                }
            }
            catch { }
        }

        public static readonly string[] ProtectedAppx =
        {
            "Microsoft.WindowsStore",
            "Microsoft.SecHealthUI",
            "Microsoft.StorePurchaseApp",
            "Microsoft.DesktopAppInstaller",
            "Microsoft.ScreenSketch",
            "Microsoft.WindowsCalculator",
            "Microsoft.WindowsNotepad",
            "Microsoft.Paint",
            "Microsoft.WindowsTerminal",
            "Microsoft.XboxGamingOverlay",
            "Microsoft.XboxIdentityProvider",
            "Microsoft.Xbox.TCUI",
            "Microsoft.GamingApp",
            "Microsoft.GamingServices"
        };

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PathMakeSystemFolderW(string pszPath);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteFileW(string lpFileName);

        public sealed class WingetQueueResult
        {
            public bool WasOffline { get; set; }
            public int SucceededCount { get; set; }
            public int TotalCount { get; set; }
            public string? ScriptPath { get; set; }
        }

        private static void ReleaseComObjectSafe(object? obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.FinalReleaseComObject(obj); } catch { }
            }
        }

        public static void EnsureExplorerShellRestored()
        {
            try
            {
                const string wl = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
                Registry.SetValue(wl, "Shell", "explorer.exe", RegistryValueKind.String);
                Registry.SetValue(wl, "AutoRestartShell", 1, RegistryValueKind.DWord);
            }
            catch { }
        }

        public static void SuspendExplorerForSetup()
        {
            try
            {
                const string wl = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
                Registry.SetValue(wl, "Shell", "explorer.exe", RegistryValueKind.String);
                Registry.SetValue(wl, "AutoRestartShell", 0, RegistryValueKind.DWord);
                foreach (var name in new[] { "explorer", "StartMenuExperienceHost" })
                {
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        try { p.Kill(); } catch { }
                    }
                }
            }
            catch { }
        }

        public static SetupPlan LoadPlanOrDefault()
        {
            string[] candidates =
            {
                @"C:\Windows\Setup\ProjectZero\setup-plan.json",
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "setup-plan.json")
            };

            foreach (var p in candidates)
            {
                if (!File.Exists(p)) continue;
                try
                {
                    using (var fs = File.OpenRead(p))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(SetupPlan));
                        if (serializer.ReadObject(fs) is SetupPlan plan) return plan;
                    }
                }
                catch
                {
                    // Fallback cleanly to sensible defaults
                }
            }

            return new SetupPlan
            {
                DefaultPcName = "ProjectZero",
                DefaultAccountName = "User",
                ApplyCarbonIcons = true,
                ApplyCustomStyle = true,
                EnableClipboardHistory = true,
                EnableStorageSenseDaily = true
            };
        }

        private static readonly System.Text.RegularExpressions.Regex SafeWingetVersionRegex =
            new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9._+-]{1,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string? SanitizeWingetVersion(string? raw)
        {
            if (raw == null) return null;
            var t = raw.Trim();
            if (t.Length == 0) return null;
            return SafeWingetVersionRegex.IsMatch(t) ? t : null;
        }

        private static readonly HashSet<string> DisallowedAccountNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ProjectZeroSetup", "Administrator", "Guest", "DefaultAccount", "WDAGUtilityAccount",
            "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "Administrators", "Users",
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static string ValidateAccountName(string raw)
        {
            var trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.Length == 0) return "Enter an account name.";
            if (trimmed.Length > 20) return "Account name must be 20 characters or fewer.";
            if (trimmed.EndsWith(".")) return "Account name cannot end with a period.";
            if (DisallowedAccountNames.Contains(trimmed))
                return "Choose a personal account name (built-in or reserved Windows names cannot be used).";
            char[] invalid = { '"', '/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>', '@' };
            if (trimmed.IndexOfAny(invalid) >= 0) return "Account name contains characters Windows does not allow.";
            return string.Empty;
        }

        public static string ValidatePcName(string raw)
        {
            var trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.Length == 0) return "Enter a PC name.";
            if (trimmed.Length > 15) return "PC name must be 15 characters or fewer.";
            if (trimmed.StartsWith("-") || trimmed.EndsWith("-")) return "PC name cannot start or end with a hyphen.";
            if (!trimmed.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-'))
                return "Use ASCII letters, numbers, and hyphens only.";
            if (trimmed.All(c => c >= '0' && c <= '9')) return "PC name cannot consist only of digits.";
            return string.Empty;
        }

        public static async Task<bool> RunWindowsAndDriverUpdatesAsync(
            bool previewMode,
            bool includeCumulativeUpdates,
            Action<int, string, string, string> reportStatus,
            CancellationToken ct)
        {
            if (previewMode)
            {
                (int pct, string head, string sub, string btn)[] stages =
                {
                    (12, "Checking network and Defender...", "Updating Microsoft Defender security intelligence...", "Checking..."),
                    (28, "Scanning Windows & driver updates...", "Checking Microsoft Update catalog for hardware drivers and patches...", "Checking..."),
                    (52, "Downloading 2 updates (42%)...", "Hardware Display & Chipset Drivers + Defender Intelligence", "Downloading..."),
                    (82, "Installing 2 updates (78%)...", includeCumulativeUpdates ? "Cumulative OS Security Update + Drivers" : "Hardware Drivers + Small Security Patch", "Installing..."),
                    (100, "System and drivers are up to date", "Installed security intelligence, hardware drivers, and small patches. Your desktop stays quiet on first boot.", "Check again")
                };

                foreach (var s in stages)
                {
                    if (ct.IsCancellationRequested) return false;
                    reportStatus(s.pct, s.head, s.sub, s.btn);
                    await Task.Delay(480, ct).ConfigureAwait(false);
                }
                return true;
            }

            return await Task.Run(() =>
            {
                string logPath = @"C:\Windows\Setup\Scripts\ProjectZero-Apply.log";
                void Log(string m)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                        File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] [Updates] {m}{Environment.NewLine}", Encoding.UTF8);
                    }
                    catch { }
                }

                string selfExe = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrWhiteSpace(selfExe) || !File.Exists(selfExe))
                {
                    reportStatus(22, "Update worker unavailable", "You can skip for now and run Windows Update anytime from Settings.", "Try again");
                    return false;
                }

                string args = includeCumulativeUpdates
                    ? "--run-updates-worker --include-cumulative"
                    : "--run-updates-worker";

                bool sawTerminalStatus = false;
                try
                {
                    using (var worker = new Process())
                    {
                        worker.StartInfo = new ProcessStartInfo
                        {
                            FileName = selfExe,
                            Arguments = args,
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            StandardOutputEncoding = Encoding.UTF8,
                            CreateNoWindow = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        };

                        worker.Start();
                        using (ct.Register(() => KillProcessTree(worker)))
                        {
                            var errTask = worker.StandardError.ReadToEndAsync();
                            string? line;
                            while ((line = worker.StandardOutput.ReadLine()) != null)
                            {
                                if (ct.IsCancellationRequested) break;
                                if (TryParseUpdateProgressLine(line, out int pct, out string head, out string detail, out string btn))
                                {
                                    if (pct >= 100 || string.Equals(btn, "Try again", StringComparison.OrdinalIgnoreCase))
                                    {
                                        sawTerminalStatus = true;
                                    }
                                    reportStatus(pct, head, detail, btn);
                                }
                            }

                            worker.WaitForExit();
                            try { errTask.Wait(1000); } catch { }

                            if (ct.IsCancellationRequested) return false;

                            int code = worker.ExitCode;
                            if (code == 0)
                            {
                                return true;
                            }

                            string errText = errTask.IsCompleted ? (errTask.Result ?? string.Empty).Trim() : string.Empty;
                            Log($"Update worker exited with code {code} (0x{unchecked((uint)code):X8}){(string.IsNullOrEmpty(errText) ? string.Empty : ": " + errText)}");
                            if (!sawTerminalStatus)
                            {
                                reportStatus(22, "Update check interrupted", $"Windows Update worker exited (0x{unchecked((uint)code):X8}). Click Try again or Skip for now.", "Try again");
                            }
                            return false;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch (Exception ex)
                {
                    Log("Update worker launch error: " + ex.Message);
                    reportStatus(22, "Update check could not start", $"{ex.Message} — Click Try again or Skip for now.", "Try again");
                    return false;
                }
            }, ct).ConfigureAwait(false);
        }

        public static int RunWindowsAndDriverUpdatesWorker(bool includeCumulativeUpdates, bool searchOnly = false)
        {
            const string logPath = @"C:\Windows\Setup\Scripts\ProjectZero-Apply.log";
            void Log(string m)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                    File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] [UpdatesWorker] {m}{Environment.NewLine}", Encoding.UTF8);
                }
                catch { }
            }

            void Emit(int pct, string headline, string detail, string btnLabel)
            {
                try
                {
                    Console.Out.WriteLine($"{UpdateProgressPrefix}{Math.Max(0, Math.Min(100, pct))}|{SanitizePipe(headline)}|{SanitizePipe(detail)}|{SanitizePipe(btnLabel)}");
                    Console.Out.Flush();
                }
                catch { }
            }

            int exitCode = 1;
            var staThread = new Thread(() =>
            {
                try
                {
                    Emit(6, "Checking internet connection...", "Verifying network reachability before contacting Windows Update...", "Checking...");
                    bool online = NetworkInterface.GetIsNetworkAvailable();
                    if (online)
                    {
                        try
                        {
                            using (var tcp = new TcpClient())
                            {
                                var connectTask = tcp.ConnectAsync("www.msftconnecttest.com", 80);
                                online = connectTask.Wait(3500) && tcp.Connected;
                            }
                        }
                        catch
                        {
                            online = false;
                        }
                    }

                    if (!online)
                    {
                        Log("Skipped updates: offline.");
                        Emit(0, "No internet connection detected", "No problem — you can skip for now and run Windows Update anytime from Settings.", "Try again");
                        exitCode = 1;
                        return;
                    }

                    Emit(14, "Starting Windows Update service...", "Preparing the Windows Update client for hardware drivers and patches...", "Checking...");
                    StartServiceIgnoreAlreadyRunning("wuauserv", Log);
                    Thread.Sleep(1200);

                    Emit(20, "Searching Windows & driver updates...", "Scanning Windows Update catalog for hardware drivers and security patches...", "Checking...");
                    object? session = null;
                    object? searcher = null;
                    object? searchResult = null;
                    object? updates = null;
                    object? downloader = null;
                    object? installer = null;
                    try
                    {
                        var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                        var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl");
                        if (sessionType == null || collType == null)
                        {
                            Log("WUA COM unavailable.");
                            Emit(100, "Windows Update will complete after sign-in", "Windows Update service is not ready yet in this session; continuing.", "Try again");
                            exitCode = 1;
                            return;
                        }

                        session = Activator.CreateInstance(sessionType)!;
                        searcher = sessionType.InvokeMember("CreateUpdateSearcher", BindingFlags.InvokeMethod, null, session, null)!;

                        Exception? lastSearchErr = null;
                        for (int attempt = 0; attempt < 2; attempt++)
                        {
                            try
                            {
                                searchResult = searcher.GetType().InvokeMember(
                                    "Search",
                                    BindingFlags.InvokeMethod,
                                    null,
                                    searcher,
                                    new object[] { "IsInstalled=0 and IsHidden=0 and BrowseOnly=0" });
                                lastSearchErr = null;
                                break;
                            }
                            catch (Exception ex) when (attempt == 0)
                            {
                                lastSearchErr = ex.InnerException ?? ex;
                                Log($"First WUA sync search deferred ({lastSearchErr.Message}); retrying in 4s...");
                                Emit(20, "Warming up Windows Update...", "First scan needed a moment; retrying automatically...", "Checking...");
                                Thread.Sleep(4000);
                            }
                            catch (Exception ex)
                            {
                                lastSearchErr = ex.InnerException ?? ex;
                            }
                        }

                        if (searchResult == null)
                        {
                            throw lastSearchErr ?? new InvalidOperationException("Windows Update search did not return a result.");
                        }

                        updates = searchResult.GetType().InvokeMember("Updates", BindingFlags.GetProperty, null, searchResult, null)!;
                        int totalFound = Convert.ToInt32(updates.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, updates, null));
                        Log($"Found {totalFound} pending Windows/driver update(s).");

                        var selectedUpdates = new List<object>();
                        var selectedTitles = new List<string>();
                        int deferredLargeCount = 0;
                        const long LargeUpdateCutoffBytes = 150L * 1024L * 1024L;

                        for (int i = 0; i < totalFound; i++)
                        {
                            object? upd = updates.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, updates, new object[] { i });
                            if (upd == null) continue;

                            string title = Convert.ToString(upd.GetType().InvokeMember("Title", BindingFlags.GetProperty, null, upd, null)) ?? $"Update {i + 1}";
                            int updType = 1;
                            long maxBytes = 0;
                            try { updType = Convert.ToInt32(upd.GetType().InvokeMember("Type", BindingFlags.GetProperty, null, upd, null)); } catch { }
                            try { maxBytes = Convert.ToInt64(upd.GetType().InvokeMember("MaxDownloadSize", BindingFlags.GetProperty, null, upd, null)); } catch { }

                            bool isLargeLcu = updType != 2 && (
                                maxBytes > LargeUpdateCutoffBytes
                                || title.IndexOf("Cumulative Update", StringComparison.OrdinalIgnoreCase) >= 0
                                || title.IndexOf("Feature Update", StringComparison.OrdinalIgnoreCase) >= 0
                                || (title.IndexOf("Security Update", StringComparison.OrdinalIgnoreCase) >= 0
                                    && (title.Contains("(26") || title.Contains("(25") || title.Contains("(24"))));

                            if (!includeCumulativeUpdates && isLargeLcu)
                            {
                                deferredLargeCount++;
                                Log($"Deferred large OS update to Settings -> Windows Update ({maxBytes / (1024 * 1024)} MB): {title}");
                                continue;
                            }

                            bool eulaOk = false;
                            try { eulaOk = Convert.ToBoolean(upd.GetType().InvokeMember("EulaAccepted", BindingFlags.GetProperty, null, upd, null)); } catch { }
                            if (!eulaOk)
                            {
                                try { upd.GetType().InvokeMember("AcceptEula", BindingFlags.InvokeMethod, null, upd, null); } catch { }
                            }

                            selectedUpdates.Add(upd);
                            selectedTitles.Add(title);
                        }

                        Log($"Selected {selectedUpdates.Count} update(s) (deferred large LCUs: {deferredLargeCount}).");

                        if (searchOnly)
                        {
                            Emit(100, "Search check complete", $"Found {totalFound} pending update(s); selected {selectedUpdates.Count}, deferred {deferredLargeCount}.", "Check again");
                            exitCode = 0;
                            return;
                        }

                        if (selectedUpdates.Count == 0)
                        {
                            string msg = deferredLargeCount > 0
                                ? $"Drivers & small patches are current ({deferredLargeCount} large monthly OS update deferred to Settings -> Windows Update)."
                                : "No pending hardware drivers or patches were found.";
                            Emit(100, "System and drivers are ready", msg, "Check again");
                            exitCode = 0;
                            return;
                        }

                        // Per-update synchronous download (STA-native, no COM callbacks or FinalReleaseComObject in loops)
                        downloader = sessionType.InvokeMember("CreateUpdateDownloader", BindingFlags.InvokeMethod, null, session, null)!;
                        var downloadedUpdates = new List<object>();
                        var downloadedTitles = new List<string>();
                        for (int i = 0; i < selectedUpdates.Count; i++)
                        {
                            int pct = 26 + (int)Math.Round(38.0 * i / selectedUpdates.Count);
                            Emit(pct, $"Downloading {i + 1} of {selectedUpdates.Count}...", selectedTitles[i], "Downloading...");
                            try
                            {
                                object singleColl = Activator.CreateInstance(collType)!;
                                singleColl.GetType().InvokeMember("Add", BindingFlags.InvokeMethod, null, singleColl, new object[] { selectedUpdates[i] });
                                downloader.GetType().InvokeMember("Updates", BindingFlags.SetProperty, null, downloader, new object[] { singleColl });
                                object dlRes = downloader.GetType().InvokeMember("Download", BindingFlags.InvokeMethod, null, downloader, null)!;
                                int dlCode = Convert.ToInt32(dlRes.GetType().InvokeMember("ResultCode", BindingFlags.GetProperty, null, dlRes, null));
                                if (dlCode == 2 || dlCode == 3)
                                {
                                    downloadedUpdates.Add(selectedUpdates[i]);
                                    downloadedTitles.Add(selectedTitles[i]);
                                }
                                else
                                {
                                    Log($"Download skipped (code {dlCode}): {selectedTitles[i]}");
                                }
                            }
                            catch (Exception ex)
                            {
                                Log($"Download error for '{selectedTitles[i]}': {(ex.InnerException ?? ex).Message}");
                            }
                        }

                        if (downloadedUpdates.Count == 0)
                        {
                            Emit(22, "Downloads did not complete", "Windows Update could not download updates right now. Click Try again or Skip for now.", "Try again");
                            exitCode = 1;
                            return;
                        }

                        // Per-update synchronous install with IsBusy, RebootRequiredBeforeInstallation, and 0x80240016 handling
                        installer = sessionType.InvokeMember("CreateUpdateInstaller", BindingFlags.InvokeMethod, null, session, null)!;
                        int installedOk = 0;
                        bool rebootPending = false;
                        for (int i = 0; i < downloadedUpdates.Count; i++)
                        {
                            bool busyWaited = false;
                            var busyDeadline = DateTime.UtcNow.AddSeconds(60);
                            while (DateTime.UtcNow < busyDeadline)
                            {
                                bool isBusy = false;
                                try { isBusy = Convert.ToBoolean(installer.GetType().InvokeMember("IsBusy", BindingFlags.GetProperty, null, installer, null)); } catch { }
                                if (!isBusy) break;
                                if (!busyWaited)
                                {
                                    busyWaited = true;
                                    Emit(66 + (int)Math.Round(30.0 * i / downloadedUpdates.Count), "Waiting for Windows background installer...", downloadedTitles[i], "Installing...");
                                }
                                Thread.Sleep(2000);
                            }

                            bool rebootBefore = false;
                            try { rebootBefore = Convert.ToBoolean(installer.GetType().InvokeMember("RebootRequiredBeforeInstallation", BindingFlags.GetProperty, null, installer, null)); } catch { }
                            if (rebootBefore)
                            {
                                Log("RebootRequiredBeforeInstallation is true; deferring remaining updates until after restart.");
                                rebootPending = true;
                                break;
                            }

                            int pct = 66 + (int)Math.Round(30.0 * i / downloadedUpdates.Count);
                            Emit(pct, $"Installing {i + 1} of {downloadedUpdates.Count}...", downloadedTitles[i], "Installing...");
                            try
                            {
                                object singleColl = Activator.CreateInstance(collType)!;
                                singleColl.GetType().InvokeMember("Add", BindingFlags.InvokeMethod, null, singleColl, new object[] { downloadedUpdates[i] });
                                installer.GetType().InvokeMember("Updates", BindingFlags.SetProperty, null, installer, new object[] { singleColl });
                                object instRes = installer.GetType().InvokeMember("Install", BindingFlags.InvokeMethod, null, installer, null)!;
                                int instCode = Convert.ToInt32(instRes.GetType().InvokeMember("ResultCode", BindingFlags.GetProperty, null, instRes, null));
                                bool reqReboot = false;
                                try { reqReboot = Convert.ToBoolean(instRes.GetType().InvokeMember("RebootRequired", BindingFlags.GetProperty, null, instRes, null)); } catch { }

                                if (instCode == 2 || instCode == 3)
                                {
                                    installedOk++;
                                    Log($"Installed (code {instCode}): {downloadedTitles[i]}");
                                }
                                else
                                {
                                    Log($"Install skipped (code {instCode}): {downloadedTitles[i]}");
                                }

                                if (reqReboot)
                                {
                                    Log($"Update requires reboot; deferring remaining updates: {downloadedTitles[i]}");
                                    rebootPending = true;
                                    break;
                                }
                            }
                            catch (Exception ex)
                            {
                                Exception inner = ex.InnerException ?? ex;
                                if (inner is COMException cex && cex.ErrorCode == unchecked((int)0x80240016))
                                {
                                    Log($"Install hit 0x80240016 (WU_E_INSTALL_NOT_ALLOWED) on '{downloadedTitles[i]}'; deferring remaining updates.");
                                    rebootPending = true;
                                    break;
                                }
                                Log($"Install error for '{downloadedTitles[i]}': {inner.Message}");
                            }
                        }

                        Log($"Worker finished: installedOk={installedOk}/{downloadedUpdates.Count}, rebootPending={rebootPending}, deferredLarge={deferredLargeCount}.");

                        if (installedOk > 0 || rebootPending)
                        {
                            string summary = rebootPending
                                ? $"Installed {installedOk} update(s). Remaining updates will finish cleanly in Settings -> Windows Update after restart."
                                : deferredLargeCount > 0
                                    ? $"Installed {installedOk} driver/security update(s). {deferredLargeCount} large monthly OS update deferred to Settings -> Windows Update."
                                    : $"Installed {installedOk} hardware driver & security update(s). Any pending restart completes after Finish.";
                            Emit(100, installedOk > 0 ? "Updates installed" : "Updates queued for restart", summary, "Check again");
                            exitCode = 0;
                        }
                        else
                        {
                            Emit(66, "Some updates could not be applied", "You can skip and let Settings -> Windows Update finish later.", "Try again");
                            exitCode = 1;
                        }
                    }
                    finally
                    {
                        ReleaseComObjectSafe(installer);
                        ReleaseComObjectSafe(downloader);
                        ReleaseComObjectSafe(updates);
                        ReleaseComObjectSafe(searchResult);
                        ReleaseComObjectSafe(searcher);
                        ReleaseComObjectSafe(session);
                    }
                }
                catch (Exception ex)
                {
                    string reason = (ex.InnerException ?? ex).Message;
                    Log("Update worker error: " + reason);
                    Emit(22, "Update check could not complete", $"{reason} — Click Try again or Skip for now.", "Try again");
                    exitCode = 1;
                }
            });

            staThread.SetApartmentState(ApartmentState.STA);
            staThread.IsBackground = false;
            staThread.Start();
            staThread.Join();
            return exitCode;
        }

        private static void StartServiceIgnoreAlreadyRunning(string serviceName, Action<string> log)
        {
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\sc.exe"),
                        Arguments = $"start {serviceName}",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    p.Start();
                    _ = p.StandardOutput.ReadToEndAsync();
                    _ = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch { }
                        log($"sc start {serviceName} timed out.");
                    }
                    else if (p.ExitCode != 0 && p.ExitCode != 1056)
                    {
                        log($"sc start {serviceName} exited with code {p.ExitCode}.");
                    }
                }
            }
            catch (Exception ex)
            {
                log($"sc start {serviceName} warn: {ex.Message}");
            }
        }

        public static async Task<(bool AccountReady, bool NeedsReboot)> ExecuteAsync(
            SetupPlan plan,
            RegionOption region,
            KeyboardOption keyboard,
            string accountName,
            string pcName,
            string password,
            bool enableClipboard,
            bool enableStorageSense,
            bool useClassicMenu,
            IReadOnlyList<string>? selectedWingetApps,
            bool previewMode,
            Action<int, string> reportProgress)
        {
            if (previewMode)
            {
                var steps = new (int pct, string msg)[]
                {
                    (18, "Applying region, time zone, and keyboard layout..."),
                    (42, "Checking remaining optional promotional apps..."),
                    (68, "Applying dark theme, privacy defaults, and Carbon icons..."),
                    (86, "Provisioning your local administrator account..."),
                    (100, "Configuration complete.")
                };
                foreach (var s in steps)
                {
                    reportProgress(s.pct, s.msg);
                    await Task.Delay(320).ConfigureAwait(false);
                }
                return (true, false);
            }

            return await Task.Run(() =>
            {
                string logPath = @"C:\Windows\Setup\Scripts\ProjectZero-Apply.log";
                void Log(string m)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                        File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] {m}{Environment.NewLine}", Encoding.UTF8);
                    }
                    catch { }
                }

                Log($"ProjectZeroSetup live execution started (OnlineOobe={plan.IsOnlineMicrosoftAccount}).");
                EnsureExplorerShellRestored();

                bool needsReboot;
                if (plan.IsOnlineMicrosoftAccount)
                {
                    reportProgress(24, "Checking any remaining optional apps...");
                    ApplyRemainingAppxAndFeatures(plan, Log);

                    reportProgress(60, "Applying theme, wallpaper, and everyday defaults...");
                    ApplyUserPreferences(plan, enableClipboard, enableStorageSense, useClassicMenu, Log);
                    ApplyWallpaperIconsAndDefaults(plan, enableClipboard, enableStorageSense, useClassicMenu, Log);
                    ApplyLiveCurrentUserThemeWallpaperAndIcons(plan, useClassicMenu, Log, waitForExplorerTaskbar: false);

                    string classicFlagPath = @"C:\Windows\Setup\ProjectZero\.classic-menu";
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(classicFlagPath)!);
                        if (useClassicMenu) File.WriteAllText(classicFlagPath, "1", Encoding.ASCII);
                        else if (File.Exists(classicFlagPath)) File.Delete(classicFlagPath);
                    }
                    catch { }

                    reportProgress(88, "Preparing your desktop...");
                    StageWingetQueue(plan, selectedWingetApps, Log);
                    needsReboot = false;
                }
                else
                {
                    reportProgress(10, "Applying region, time zone, and keyboard layout...");
                    ApplyRegionKeyboardTimeZone(region, keyboard, Log);

                    reportProgress(28, "Checking any remaining optional apps...");
                    ApplyRemainingAppxAndFeatures(plan, Log);

                    reportProgress(60, "Applying theme, wallpaper, and everyday defaults...");
                    ApplyUserPreferences(plan, enableClipboard, enableStorageSense, useClassicMenu, Log);
                    ApplyWallpaperIconsAndDefaults(plan, enableClipboard, enableStorageSense, useClassicMenu, Log);

                    reportProgress(86, "Creating your local account and setting PC name...");
                    StageWingetQueue(plan, selectedWingetApps, Log);
                    bool accountReady;
                    (accountReady, needsReboot) = ApplyAccountAndPcName(plan, accountName, pcName, password, useClassicMenu, Log);
                    if (!accountReady)
                    {
                        // Leave .completed unwritten and the resume guard in place so setup can be retried, even after a restart.
                        Log("Local account could not be created; waiting for retry.");
                        return (false, needsReboot);
                    }
                }

                EnsureExplorerShellRestored();
                if (plan.DisableHibernation)
                {
                    ApplyDisableHibernationLive(Log);
                }
                if (plan.DisableReservedStorage)
                {
                    ApplyDisableReservedStorageLive(Log);
                }
                InstallProjectZeroControlAndShortcuts(plan, Log);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CompletedMarkerPath)!);
                    File.WriteAllText(CompletedMarkerPath, DateTime.UtcNow.ToString("O"), Encoding.UTF8);
                }
                catch { }
                ClearStage2ResumeGuard();
                Log($"ProjectZeroSetup live execution complete. needsReboot={needsReboot}");
                reportProgress(100, "All optimizations applied.");
                return (true, needsReboot);
            }).ConfigureAwait(false);
        }

        private const string LocaleChoicePath = @"C:\Windows\Setup\ProjectZero\locale-choice.txt";

        private static string BuildInternationalSettingsPowerShell(
            int geoId,
            string culture,
            string languageTag,
            string inputTip,
            bool copyToSystem)
        {
            var ps = new StringBuilder();
            ps.AppendLine($"Set-WinHomeLocation -GeoId {geoId} -ErrorAction SilentlyContinue");
            ps.AppendLine($"Set-Culture '{EscapePs(culture)}' -ErrorAction SilentlyContinue");
            ps.AppendLine("Set-WinUILanguageOverride -Language en-US -ErrorAction SilentlyContinue");
            ps.AppendLine($"$list = New-WinUserLanguageList '{EscapePs(languageTag)}'");
            ps.AppendLine($"$list[0].InputMethodTips.Clear(); $list[0].InputMethodTips.Add('{EscapePs(inputTip)}')");
            if (!string.Equals(languageTag, "en-US", StringComparison.OrdinalIgnoreCase))
            {
                ps.AppendLine("$en = New-WinUserLanguageList 'en-US'; $list.Add($en[0])");
            }
            ps.AppendLine("Set-WinUserLanguageList $list -Force -ErrorAction SilentlyContinue");
            if (copyToSystem)
            {
                ps.AppendLine("Copy-UserInternationalSettingsToSystem -WelcomeScreen $true -NewUser $true -ErrorAction SilentlyContinue");
            }
            return ps.ToString();
        }

        private static void ApplyDisableHibernationLive(Action<string> log)
        {
            try
            {
                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled", 0, RegistryValueKind.DWord);
                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabledDefault", 0, RegistryValueKind.DWord);
                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0, RegistryValueKind.DWord);
                RunProcess("powercfg.exe", "/hibernate off", log, 10000);
                RunProcess("powercfg.exe", "/change hibernate-timeout-ac 0", log, 6000);
                RunProcess("powercfg.exe", "/change hibernate-timeout-dc 0", log, 6000);
                RunProcess("powercfg.exe", "/setacvalueindex SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE 0", log, 6000);
                RunProcess("powercfg.exe", "/setdcvalueindex SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE 0", log, 6000);
                RunProcess("powercfg.exe", "/setactive SCHEME_CURRENT", log, 6000);
            }
            catch (Exception ex)
            {
                log("Hibernation disable warn: " + ex.Message);
            }
        }

        private static void ApplyDisableReservedStorageLive(Action<string> log)
        {
            try
            {
                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager", "ShippedWithReserves", 0, RegistryValueKind.DWord);
                RunProcess("dism.exe", "/Online /Set-ReservedStorageState /State:Disabled", log, 20000);
            }
            catch (Exception ex)
            {
                log("Reserved storage disable warn: " + ex.Message);
            }
        }

        private static void ApplyRegionKeyboardTimeZone(RegionOption region, KeyboardOption keyboard, Action<string> log)
        {
            RunProcess("tzutil.exe", $"/s \"{region.TimeZoneId}\"", log, 15000);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LocaleChoicePath)!);
                File.WriteAllText(
                    LocaleChoicePath,
                    $"{region.GeoId}|{region.Culture}|{keyboard.LanguageTag}|{keyboard.InputTip}",
                    Encoding.UTF8);
            }
            catch (Exception ex)
            {
                log("Locale persist warn: " + ex.Message);
            }

            string script = BuildInternationalSettingsPowerShell(
                region.GeoId,
                region.Culture,
                keyboard.LanguageTag,
                keyboard.InputTip,
                copyToSystem: true);
            RunPowerShellFile(script, log, 25000);
        }

        private static void ApplyRemainingAppxAndFeatures(SetupPlan plan, Action<string> log)
        {
            var sb = new StringBuilder();
            string protectedArray = string.Join(",", ProtectedAppx.Select(p => $"'{EscapePs(p)}'"));
            sb.AppendLine($"$protected = @({protectedArray})");
            sb.AppendLine("$protectedTokens = @('WindowsStore','SecHealthUI','StorePurchaseApp','DesktopAppInstaller','VCLibs','UI.Xaml','NET.Native','WindowsDefender','Defender','Servicing','GamingServices','XboxIdentityProvider','WindowsTerminal')");

            if (plan.AppxPatterns != null && plan.AppxPatterns.Count > 0)
            {
                string arr = string.Join(",", plan.AppxPatterns.Select(p => $"'{EscapePs(p)}'"));
                sb.AppendLine($"$patterns = @({arr})");
                sb.AppendLine(@"
$pkgs = Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue
$targets = @()
foreach ($pkg in $pkgs) {
    if ($protected -contains $pkg.DisplayName) { continue }
    $isProt = $false; foreach ($tk in $protectedTokens) { if ($pkg.DisplayName -like ""*$tk*"" -or $pkg.PackageName -like ""*$tk*"") { $isProt = $true; break } }
    if ($isProt) { continue }
    $matched = $false
    foreach ($grp in $patterns) {
        if ($matched) { break }
        foreach ($p in ($grp -split '\|')) {
            $t = $p.Trim(); if (-not $t) { continue }
            if (($t.Contains('*') -and ($pkg.DisplayName -like $t -or $pkg.PackageName -like $t)) -or ($pkg.DisplayName -eq $t -or $pkg.PackageName -like ""*$t*"")) {
                $targets += $pkg; $matched = $true; break
            }
        }
    }
}
foreach ($p in $targets) {
    Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -AllUsers -ErrorAction SilentlyContinue | Out-Null
    Get-AppxPackage -AllUsers | Where-Object { $_.Name -eq $p.DisplayName } | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
}
");
            }

            if (plan.CapabilityPatterns != null && plan.CapabilityPatterns.Count > 0)
            {
                string arr = string.Join(",", plan.CapabilityPatterns.Select(p => $"'{EscapePs(p)}'"));
                sb.AppendLine($"$capLog = 'C:\\Windows\\Setup\\Scripts\\ProjectZero-Apply.log'");
                sb.AppendLine($"foreach ($pat in @({arr})) {{ Get-WindowsCapability -Online -ErrorAction SilentlyContinue | Where-Object {{ $_.State -ne 'NotPresent' -and $_.Name -like $pat }} | ForEach-Object {{ $before = $_.State; $cn = $_.Name; $r = Remove-WindowsCapability -Online -Name $cn -ErrorAction SilentlyContinue; $after = (Get-WindowsCapability -Online -Name $cn -ErrorAction SilentlyContinue).State; Add-Content -Path $capLog -Value \"[$((Get-Date).ToString('HH:mm:ss'))] [Cap] $cn : $before -> $after (ok=$([bool]$r))\" -Encoding UTF8 -ErrorAction SilentlyContinue }} }}");
            }

            if (plan.FeatureNames != null && plan.FeatureNames.Count > 0)
            {
                string arr = string.Join(",", plan.FeatureNames.Select(p => $"'{EscapePs(p)}'"));
                sb.AppendLine($"$featLog = 'C:\\Windows\\Setup\\Scripts\\ProjectZero-Apply.log'");
                sb.AppendLine($"foreach ($fn in @({arr})) {{ $before = (Get-WindowsOptionalFeature -Online -FeatureName $fn -ErrorAction SilentlyContinue).State; if ($before -and $before -ne 'Disabled') {{ $r = Disable-WindowsOptionalFeature -Online -FeatureName $fn -NoRestart -ErrorAction SilentlyContinue; $after = (Get-WindowsOptionalFeature -Online -FeatureName $fn -ErrorAction SilentlyContinue).State; Add-Content -Path $featLog -Value \"[$((Get-Date).ToString('HH:mm:ss'))] [Feat] $fn : $before -> $after (ok=$([bool]$r))\" -Encoding UTF8 -ErrorAction SilentlyContinue }} }}");
            }

            if (plan.RemoveOneDrive)
            {
                sb.AppendLine(@"
Get-Process OneDrive -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
$od64 = Join-Path $env:SystemRoot 'SysWOW64\OneDriveSetup.exe'
$od32 = Join-Path $env:SystemRoot 'System32\OneDriveSetup.exe'
$odExe = if (Test-Path $od64) { $od64 } elseif (Test-Path $od32) { $od32 } else { $null }
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($isAdmin -and $odExe) { Start-Process -FilePath $odExe -ArgumentList '/uninstall' -NoNewWindow -Wait -ErrorAction SilentlyContinue }
reg add 'HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' /v System.IsPinnedToNameSpaceTree /t REG_DWORD /d 0 /f 2>&1 | Out-Null
reg add 'HKCR\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' /v System.IsPinnedToNameSpaceTree /t REG_DWORD /d 0 /f 2>&1 | Out-Null
reg add 'HKCR\Wow6432Node\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' /v System.IsPinnedToNameSpaceTree /t REG_DWORD /d 0 /f 2>&1 | Out-Null
");
            }

            RunPowerShellFile(sb.ToString(), log, 180000);
        }

        private static void ApplyUserPreferences(SetupPlan plan, bool enableClipboard, bool enableStorageSense, bool useClassicMenu, Action<string> log)
        {
            try
            {
                Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Clipboard", "EnableClipboardHistory", enableClipboard ? 1 : 0, RegistryValueKind.DWord);
                const string ssKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy";
                int ssVal = enableStorageSense ? 1 : 0;
                Registry.SetValue(ssKey, "01", ssVal, RegistryValueKind.DWord);
                Registry.SetValue(ssKey, "2048", ssVal, RegistryValueKind.DWord);
                Registry.SetValue(ssKey, "04", ssVal, RegistryValueKind.DWord);
                // Undo the 1-day Recycle Bin cleanup that earlier versions set; any other user choice stays.
                if (Registry.GetValue(ssKey, "256", null) is int binDays && binDays == 1)
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(ssKey.Substring(@"HKEY_CURRENT_USER\".Length), true))
                    {
                        k?.DeleteValue("08", false);
                        k?.DeleteValue("256", false);
                    }
                }

                if (plan.ApplyCustomStyle)
                {
                    int lightVal = plan.IsLightTheme ? 1 : 0;
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", lightVal, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", lightVal, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338387Enabled", 0, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenEnabled", 0, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel", "{2cc5ca98-6485-489a-920e-b3e88a6ccce3}", 1, RegistryValueKind.DWord);

                    const string advKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
                    Registry.SetValue(advKey, "TaskbarAl", plan.TaskbarLeft ? 0 : 1, RegistryValueKind.DWord);
                    Registry.SetValue(advKey, "ShowTaskViewButton", plan.HideTaskViewButton ? 0 : 1, RegistryValueKind.DWord);
                    try { Registry.SetValue(advKey, "TaskbarDa", plan.HideWidgetsButton ? 0 : 1, RegistryValueKind.DWord); }
                    catch (Exception ex) { log("TaskbarDa warn (OS-protected): " + ex.Message); }
                    Registry.SetValue(advKey, "TaskbarMn", plan.HideChatButton ? 0 : 1, RegistryValueKind.DWord);
                    Registry.SetValue(advKey, "HideFileExt", plan.ShowFileExtensions ? 0 : 1, RegistryValueKind.DWord);
                    Registry.SetValue(advKey, "Hidden", plan.ShowHiddenFiles ? 1 : 2, RegistryValueKind.DWord);
                    Registry.SetValue(advKey, "LaunchTo", plan.OpenExplorerToThisPc ? 1 : 2, RegistryValueKind.DWord);
                    Registry.SetValue(advKey, "UseCompactMode", plan.UseCompactExplorerView ? 1 : 0, RegistryValueKind.DWord);
                    Registry.SetValue($@"{advKey}\TaskbarDeveloperSettings", "TaskbarEndTask", plan.EnableTaskbarEndTask ? 1 : 0, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", plan.HideTaskbarSearch ? 0 : 1, RegistryValueKind.DWord);

                    ApplyAccentColorToHiveRoot("HKEY_CURRENT_USER", plan.AccentColorHex);
                }

                if (useClassicMenu)
                {
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", "", RegistryValueKind.String);
                }

                ApplyUserPrivacySettingsToCurrentUser(plan, log);
            }
            catch (Exception ex)
            {
                log("Prefs warn: " + ex.Message);
            }
        }

        private static void ApplyUserPrivacySettingsToCurrentUser(SetupPlan plan, Action<string> log)
        {
            if (plan.PrivacyPolicyIds == null || plan.PrivacyPolicyIds.Count == 0) return;

            void TrySet(string key, string name, object value, RegistryValueKind kind)
            {
                try { Registry.SetValue(key, name, value, kind); }
                catch (Exception ex) { log($"Privacy key warn ({key}\\{name}): {ex.Message}"); }
            }

            var ids = new HashSet<string>(plan.PrivacyPolicyIds, StringComparer.OrdinalIgnoreCase);

            if (ids.Contains("cat-a-getstarted"))
            {
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableGetStarted", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\CloudContent", "DisableWindowsSpotlightWindowsWelcomeExperience", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", 0, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-310093Enabled", 0, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, RegistryValueKind.DWord);
            }

            if (ids.Contains("cat-b-privacy-diag-required"))
            {
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "MaxTelemetryAllowed", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "MaxTelemetryAllowed", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Diagnostics\DiagTrack", "ShowedToastAtLevel", 1, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-privacy-advertising-id"))
            {
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-privacy-consumer-features"))
            {
                const string cdm = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
                foreach (var v in new[] { "SilentInstalledAppsEnabled", "ContentDeliveryAllowed", "OemPreInstalledAppsEnabled", "PreInstalledAppsEnabled", "PreInstalledAppsEverEnabled", "SoftLandingEnabled", "SystemPaneSuggestionsEnabled", "SubscribedContentEnabled", "SubscribedContent-310093Enabled", "SubscribedContent-338387Enabled", "SubscribedContent-338388Enabled", "SubscribedContent-338389Enabled", "SubscribedContent-338393Enabled", "SubscribedContent-353694Enabled", "SubscribedContent-353696Enabled" })
                {
                    TrySet(cdm, v, 0, RegistryValueKind.DWord);
                }
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_IrisRecommendations", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-privacy-lockscreen-tips"))
            {
                const string cdm = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
                TrySet(cdm, "RotatingLockScreenEnabled", 0, RegistryValueKind.DWord);
                TrySet(cdm, "RotatingLockScreenOverlayEnabled", 0, RegistryValueKind.DWord);
                TrySet(cdm, "SubscribedContent-338387Enabled", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-privacy-start-websearch"))
            {
                TrySet(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-gaming-disable-gamedvr"))
            {
                TrySet(@"HKEY_CURRENT_USER\System\GameConfigStore", "GameDVR_Enabled", 0, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-privacy-widgets-policy"))
            {
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-privacy-copilot-policy"))
            {
                TrySet(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-privacy-bg-apps"))
            {
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", 0, RegistryValueKind.DWord);
            }
            if (ids.Contains("cat-b-perm-location"))
            {
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", "DisableLocation", 1, RegistryValueKind.DWord);
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Deny", RegistryValueKind.String);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Deny", RegistryValueKind.String);
            }
            if (ids.Contains("cat-b-perm-camera"))
            {
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam", "Value", "Deny", RegistryValueKind.String);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam", "Value", "Deny", RegistryValueKind.String);
            }
            if (ids.Contains("cat-b-perm-microphone"))
            {
                TrySet(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone", "Value", "Deny", RegistryValueKind.String);
                TrySet(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone", "Value", "Deny", RegistryValueKind.String);
            }
        }

        private static void ApplyWallpaperIconsAndDefaults(
            SetupPlan plan,
            bool enableClipboard,
            bool enableStorageSense,
            bool useClassicMenu,
            Action<string> log)
        {
            try
            {
                if (plan.ApplyCustomStyle && !string.IsNullOrWhiteSpace(plan.WallpaperPath) && File.Exists(plan.WallpaperPath))
                {
                    Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallpaperStyle", "10", RegistryValueKind.String);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "TileWallpaper", "0", RegistryValueKind.String);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", plan.WallpaperPath, RegistryValueKind.String);
                    SystemParametersInfo(20, 0, plan.WallpaperPath, 3);
                }

                if (plan.ApplyCustomStyle && plan.ApplyCarbonIcons)
                {
                    const string ir = @"C:\Windows\Web\ProjectZero\Icons";
                    StripIconZoneIdentifiers(ir);
                    ApplyCarbonIconsToRoot(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID", ir);
                    ApplyCarbonIconsToRoot(@"HKEY_CURRENT_USER\Software\Classes\CLSID", ir);
                    ApplyCarbonProgIdsToClasses(@"HKEY_CURRENT_USER\Software\Classes", ir);
                    ApplyCarbonFolderIniForCurrentUser(ir);
                    ApplyShortcutIcons(ir);
                }

                // Also stamp Default\NTUSER.DAT so any newly created real user profile inherits everything cleanly
                var sb = new StringBuilder();
                sb.AppendLine("$defHive = 'C:\\Users\\Default\\NTUSER.DAT'");
                sb.AppendLine("$defKey = 'HKLM\\PZ_DEF_APPLY'");
                sb.AppendLine("& C:\\Windows\\System32\\reg.exe load $defKey $defHive 2>&1 | Out-Null");
                sb.AppendLine("if ($LASTEXITCODE -eq 0) { try {");
                sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Clipboard', 'EnableClipboardHistory', {(enableClipboard ? 1 : 0)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                int ssVal = enableStorageSense ? 1 : 0;
                sb.AppendLine("  $ss = 'HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\StorageSense\\Parameters\\StoragePolicy'");
                foreach (var name in new[] { "01", "2048", "04" })
                {
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($ss, '{name}', {ssVal}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                }
                sb.AppendLine("  if ([Microsoft.Win32.Registry]::GetValue($ss, '256', $null) -eq 1) { foreach ($n in '08','256') { & C:\\Windows\\System32\\reg.exe delete $ss /v $n /f 2>&1 | Out-Null } }");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Serialize', 'StartupDelayInMSec', 0, [Microsoft.Win32.RegistryValueKind]::DWord)");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Control Panel\\Desktop', 'MenuShowDelay', '150', [Microsoft.Win32.RegistryValueKind]::String)");
                if (plan.ApplyCustomStyle)
                {
                    int lightVal = plan.IsLightTheme ? 1 : 0;
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize', 'AppsUseLightTheme', {lightVal}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize', 'SystemUsesLightTheme', {lightVal}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    if (!plan.IsLightTheme)
                    {
                        sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes', 'CurrentTheme', 'C:\\Windows\\Resources\\Themes\\dark.theme', [Microsoft.Win32.RegistryValueKind]::String)");
                        sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes', 'InstallTheme', 'C:\\Windows\\Resources\\Themes\\dark.theme', [Microsoft.Win32.RegistryValueKind]::String)");
                    }
                    sb.AppendLine("  $adv = 'HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced'");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($adv, 'TaskbarAl', {(plan.TaskbarLeft ? 0 : 1)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($adv, 'ShowTaskViewButton', {(plan.HideTaskViewButton ? 0 : 1)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  try {{ [Microsoft.Win32.Registry]::SetValue($adv, 'TaskbarDa', {(plan.HideWidgetsButton ? 0 : 1)}, [Microsoft.Win32.RegistryValueKind]::DWord) }} catch {{}}");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($adv, 'TaskbarMn', {(plan.HideChatButton ? 0 : 1)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($adv, 'HideFileExt', {(plan.ShowFileExtensions ? 0 : 1)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($adv, 'Hidden', {(plan.ShowHiddenFiles ? 1 : 2)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($adv, 'LaunchTo', {(plan.OpenExplorerToThisPc ? 1 : 2)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue($adv, 'UseCompactMode', {(plan.UseCompactExplorerView ? 1 : 0)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue(\"$adv\\TaskbarDeveloperSettings\", 'TaskbarEndTask', {(plan.EnableTaskbarEndTask ? 1 : 0)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Search', 'SearchboxTaskbarMode', {(plan.HideTaskbarSearch ? 0 : 1)}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager', 'SubscribedContent-338387Enabled', 0, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\HideDesktopIcons\\NewStartPanel', '{2cc5ca98-6485-489a-920e-b3e88a6ccce3}', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
                    if (TryHexToAbgrInt32(plan.AccentColorHex, out int abgr) &&
                        TryHexToArgbInt32(plan.AccentColorHex, out int argb) &&
                        TryBuildAccentPaletteBytes(plan.AccentColorHex, out byte[] palette))
                    {
                        var paletteCsv = string.Join(",", palette);
                        sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize', 'ColorPrevalence', 0, [Microsoft.Win32.RegistryValueKind]::DWord)");
                        sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\DWM', 'AccentColor', {abgr}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                        sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\DWM', 'ColorizationColor', {argb}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                        sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\DWM', 'ColorizationAfterglow', {argb}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                        sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent', 'AccentColorMenu', {abgr}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                        sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent', 'StartColorMenu', {abgr}, [Microsoft.Win32.RegistryValueKind]::DWord)");
                        sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent', 'AccentPalette', ([byte[]]@({paletteCsv})), [Microsoft.Win32.RegistryValueKind]::Binary)");
                    }
                    if (!string.IsNullOrWhiteSpace(plan.WallpaperPath) && File.Exists(plan.WallpaperPath))
                    {
                        sb.AppendLine($"  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Control Panel\\Desktop', 'WallPaper', '{EscapePs(plan.WallpaperPath)}', [Microsoft.Win32.RegistryValueKind]::String)");
                        sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Control Panel\\Desktop', 'WallpaperStyle', '10', [Microsoft.Win32.RegistryValueKind]::String)");
                        sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Control Panel\\Desktop', 'TileWallpaper', '0', [Microsoft.Win32.RegistryValueKind]::String)");
                    }
                }
                if (useClassicMenu)
                {
                    sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32', '', '', [Microsoft.Win32.RegistryValueKind]::String)");
                }
                else
                {
                    sb.AppendLine("  Remove-Item -Path 'Registry::HKEY_LOCAL_MACHINE\\PZ_DEF_APPLY\\Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}' -Recurse -Force -ErrorAction SilentlyContinue");
                }
                sb.AppendLine("} finally {");
                sb.AppendLine("  [GC]::Collect(); [GC]::WaitForPendingFinalizers()");
                sb.AppendLine("  for ($i=0; $i -lt 3; $i++) { & C:\\Windows\\System32\\reg.exe unload $defKey 2>&1 | Out-Null; if ($LASTEXITCODE -eq 0) { break }; Start-Sleep -Milliseconds 250 }");
                sb.AppendLine("} }");
                RunPowerShellFile(sb.ToString(), log, 20000);
            }
            catch (Exception ex)
            {
                log("Style warn: " + ex.Message);
            }
        }

        private static void ApplyCarbonIconsToRoot(string clsidRoot, string ir)
        {
            Registry.SetValue($@"{clsidRoot}\{{20D04FE0-3AEA-1069-A2D8-08002B30309D}}\DefaultIcon", "", $@"{ir}\this-pc.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{59031A47-3F72-44A7-89C5-5595FE6B30EE}}\DefaultIcon", "", $@"{ir}\user-folder.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}}\DefaultIcon", "", $@"{ir}\network.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{645FF040-5081-101B-9F08-00AA002F954E}}\DefaultIcon", "", $@"{ir}\recycle-empty.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{645FF040-5081-101B-9F08-00AA002F954E}}\DefaultIcon", "empty", $@"{ir}\recycle-empty.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{645FF040-5081-101B-9F08-00AA002F954E}}\DefaultIcon", "full", $@"{ir}\recycle-full.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}}\DefaultIcon", "", $@"{ir}\control-panel.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{26EE0668-A00A-44D7-9371-BEB064C98683}}\DefaultIcon", "", $@"{ir}\control-panel.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{ED7BA470-8E54-465E-825C-99712043E01C}}\DefaultIcon", "", $@"{ir}\control-panel.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}}\DefaultIcon", "", $@"{ir}\folder-desktop.ico,0", RegistryValueKind.ExpandString);
            // Primary and secondary KnownFolder CLSIDs for Documents, Downloads, Pictures, Music, Videos
            Registry.SetValue($@"{clsidRoot}\{{d3162b92-9365-467a-956b-92703aca08af}}\DefaultIcon", "", $@"{ir}\folder-documents.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}}\DefaultIcon", "", $@"{ir}\folder-documents.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{088e3905-0323-4b02-9826-5d99428e115f}}\DefaultIcon", "", $@"{ir}\folder-downloads.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{374DE290-123F-4565-9164-39C4925E467B}}\DefaultIcon", "", $@"{ir}\folder-downloads.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{24ad3ad4-a569-4530-98e1-ab02f941dfa4}}\DefaultIcon", "", $@"{ir}\folder-pictures.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}}\DefaultIcon", "", $@"{ir}\folder-pictures.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}}\DefaultIcon", "", $@"{ir}\folder-music.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{1CF1260C-4DD0-4ebb-811F-33C572699FDE}}\DefaultIcon", "", $@"{ir}\folder-music.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}}\DefaultIcon", "", $@"{ir}\folder-videos.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{A0953C92-50DC-43bf-BE83-3742FED03C9C}}\DefaultIcon", "", $@"{ir}\folder-videos.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{f874310e-b6b7-47dc-bc84-b9e6b38f5903}}\DefaultIcon", "", $@"{ir}\home.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}}\DefaultIcon", "", $@"{ir}\gallery.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{1777F761-68AD-4D8A-87BD-30B759FA33DD}}\DefaultIcon", "", $@"{ir}\folder-favorites.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968}}\DefaultIcon", "", $@"{ir}\folder-favorites.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{56784854-C6CB-462B-8169-88E350ACB882}}\DefaultIcon", "", $@"{ir}\user-folder.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4}}\DefaultIcon", "", $@"{ir}\folder.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{7D1D3A04-DEBB-4115-95CF-2F29DA2920DA}}\DefaultIcon", "", $@"{ir}\folder.ico,0", RegistryValueKind.ExpandString);
            Registry.SetValue($@"{clsidRoot}\{{0DB7E03F-FC29-4DC6-9020-FF41B59E513A}}\DefaultIcon", "", $@"{ir}\folder.ico,0", RegistryValueKind.ExpandString);
        }

        private static void ApplyCarbonProgIdsToClasses(string classesRoot, string ir)
        {
            var map = new (string ProgId, string Ico)[]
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
            foreach (var item in map)
            {
                try
                {
                    Registry.SetValue($@"{classesRoot}\{item.ProgId}\DefaultIcon", "", $@"{ir}\{item.Ico},0", RegistryValueKind.String);
                }
                catch { }
            }
        }

        private static void StripIconZoneIdentifiers(string ir)
        {
            if (string.IsNullOrWhiteSpace(ir) || !Directory.Exists(ir)) return;
            try
            {
                foreach (var f in Directory.GetFiles(ir, "*.ico"))
                {
                    try { DeleteFileW(f + ":Zone.Identifier"); } catch { }
                }
            }
            catch { }
        }

        private static void ApplyCarbonFolderIniForCurrentUser(string ir)
        {
            var folders = new (Environment.SpecialFolder folder, string ico, int resId)[]
            {
                (Environment.SpecialFolder.DesktopDirectory, "folder-desktop.ico", -21769),
                (Environment.SpecialFolder.MyDocuments, "folder-documents.ico", -21770),
                (Environment.SpecialFolder.MyPictures, "folder-pictures.ico", -21779),
                (Environment.SpecialFolder.MyMusic, "folder-music.ico", -21790),
                (Environment.SpecialFolder.MyVideos, "folder-videos.ico", -21791),
                (Environment.SpecialFolder.Favorites, "folder-favorites.ico", -21796)
            };
            foreach (var f in folders)
            {
                SetFolderDesktopIni(Environment.GetFolderPath(f.folder), $@"{ir}\{f.ico}", f.resId);
            }
            SetFolderDesktopIni(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                $@"{ir}\folder-downloads.ico",
                -21798);
        }

        private static void SetFolderDesktopIni(string folderPath, string iconPath, int localizedResourceId)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath) || !File.Exists(iconPath)) return;
            try
            {
                string iniPath = Path.Combine(folderPath, "desktop.ini");
                if (File.Exists(iniPath)) File.SetAttributes(iniPath, FileAttributes.Normal);
                string content =
                    $"[.ShellClassInfo]{Environment.NewLine}" +
                    $"LocalizedResourceName=@%SystemRoot%\\system32\\shell32.dll,{localizedResourceId}{Environment.NewLine}" +
                    $"IconResource={iconPath},0{Environment.NewLine}";
                File.WriteAllText(iniPath, content, Encoding.Unicode);
                File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);
                try { PathMakeSystemFolderW(folderPath); } catch { }
                var di = new DirectoryInfo(folderPath);
                di.Attributes |= FileAttributes.ReadOnly;
            }
            catch { }
        }

        private static (bool AccountReady, bool NeedsReboot) ApplyAccountAndPcName(
            SetupPlan plan,
            string accountName,
            string pcName,
            string password,
            bool useClassicMenu,
            Action<string> log)
        {
            string cleanUser = accountName.Trim();
            string cleanPc = pcName.Trim();
            string currentUser = Environment.UserName ?? string.Empty;
            bool isTempSetupAccount = currentUser.Equals("ProjectZeroSetup", StringComparison.OrdinalIgnoreCase)
                || currentUser.Equals("ZeroUser", StringComparison.OrdinalIgnoreCase);

            bool renamedPc = !string.IsNullOrWhiteSpace(cleanPc)
                && !string.Equals(cleanPc, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            bool createdRealAccount = false;
            bool accountRequired = false;
            Dictionary<string, string>? childEnv = null;
            string okMarkerPath = Path.Combine(Path.GetTempPath(), $"pz_acct_ok_{Guid.NewGuid():N}.txt");

            if (isTempSetupAccount && !string.IsNullOrWhiteSpace(cleanUser)
                && !cleanUser.Equals(currentUser, StringComparison.OrdinalIgnoreCase))
            {
                accountRequired = true;
                string systemCleanupPath = @"C:\Windows\Setup\ProjectZero\RemoveTempSetup.ps1";
                string classicFlagPath = @"C:\Windows\Setup\ProjectZero\.classic-menu";
                bool applyCustomIcons = plan.ApplyCustomStyle && plan.ApplyCarbonIcons;
                var systemCleanupPs = BuildSystemCleanupScript(currentUser, applyCustomIcons);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(systemCleanupPath)!);
                    File.WriteAllText(systemCleanupPath, systemCleanupPs, new UTF8Encoding(true));
                    File.WriteAllText(classicFlagPath, useClassicMenu ? "1" : "0", Encoding.ASCII);
                }
                catch (Exception ex)
                {
                    log("SystemCleanup stage warn: " + ex.Message);
                }

                sb.AppendLine($"$targetUser = '{EscapePs(cleanUser)}'");
                sb.AppendLine($"$tempUser = '{EscapePs(currentUser)}'");
                sb.AppendLine($"$okMarker = '{EscapePs(okMarkerPath)}'");
                sb.AppendLine("$existing = Get-LocalUser -Name $targetUser -ErrorAction SilentlyContinue");
                sb.AppendLine("if (-not $existing) {");
                if (!string.IsNullOrEmpty(password))
                {
                    childEnv = new Dictionary<string, string> { ["PZ_USER_PWD"] = password };
                    sb.AppendLine("  $sec = ConvertTo-SecureString $env:PZ_USER_PWD -AsPlainText -Force");
                    sb.AppendLine("  New-LocalUser -Name $targetUser -Password $sec -FullName $targetUser -PasswordNeverExpires -ErrorAction SilentlyContinue | Out-Null");
                }
                else
                {
                    sb.AppendLine("  New-LocalUser -Name $targetUser -NoPassword -FullName $targetUser -PasswordNeverExpires -ErrorAction SilentlyContinue | Out-Null");
                    sb.AppendLine("  if (-not (Get-LocalUser -Name $targetUser -ErrorAction SilentlyContinue)) {");
                    sb.AppendLine("    & C:\\Windows\\System32\\net.exe user \"$targetUser\" /add /passwordreq:no 2>&1 | Out-Null");
                    sb.AppendLine("  }");
                }
                sb.AppendLine("}");
                sb.AppendLine("Enable-LocalUser -Name $targetUser -ErrorAction SilentlyContinue");
                sb.AppendLine("Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $targetUser -ErrorAction SilentlyContinue");
                sb.AppendLine("& C:\\Windows\\System32\\net.exe localgroup Administrators \"$targetUser\" /add 2>&1 | Out-Null");
                sb.AppendLine();
                sb.AppendLine("$verified = Get-LocalUser -Name $targetUser -ErrorAction SilentlyContinue");
                sb.AppendLine("if ($verified -and $verified.Enabled) {");
                sb.AppendLine("  $wl = 'HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon'");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue($wl, 'Shell', 'explorer.exe', [Microsoft.Win32.RegistryValueKind]::String)");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue($wl, 'AutoRestartShell', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue($wl, 'DefaultUserName', $targetUser, [Microsoft.Win32.RegistryValueKind]::String)");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue($wl, 'LastUsedUsername', $targetUser, [Microsoft.Win32.RegistryValueKind]::String)");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue($wl, 'AutoAdminLogon', '0', [Microsoft.Win32.RegistryValueKind]::String)");
                sb.AppendLine("  & C:\\Windows\\System32\\reg.exe delete 'HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon' /v AutoLogonSID /f 2>&1 | Out-Null");
                sb.AppendLine("  & C:\\Windows\\System32\\reg.exe delete 'HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon' /v DefaultPassword /f 2>&1 | Out-Null");
                sb.AppendLine("  & C:\\Windows\\System32\\reg.exe delete 'HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon' /v AutoLogonCount /f 2>&1 | Out-Null");
                sb.AppendLine("  & C:\\Windows\\System32\\reg.exe delete 'HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon' /v DefaultDomainName /f 2>&1 | Out-Null");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\PasswordLess\\Device', 'DevicePasswordLessBuildVersion', 0, [Microsoft.Win32.RegistryValueKind]::DWord)");
                sb.AppendLine("  Disable-LocalUser -Name $tempUser -ErrorAction SilentlyContinue");
                sb.AppendLine("  & C:\\Windows\\System32\\net.exe user \"$tempUser\" /active:no 2>&1 | Out-Null");
                sb.AppendLine("  [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\RunOnce', 'ProjectZeroCleanup', '\"C:\\Windows\\Setup\\ProjectZero\\ProjectZeroSetup.exe\" --finish-first-logon', [Microsoft.Win32.RegistryValueKind]::String)");
                sb.AppendLine("  try {");
                sb.AppendLine("    $act = New-ScheduledTaskAction -Execute 'C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe' -Argument '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"C:\\Windows\\Setup\\ProjectZero\\RemoveTempSetup.ps1\"'");
                sb.AppendLine("    $trg = New-ScheduledTaskTrigger -AtStartup");
                sb.AppendLine("    $prn = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest");
                sb.AppendLine("    Register-ScheduledTask -TaskName 'ProjectZeroCleanup' -Action $act -Trigger $trg -Principal $prn -Force | Out-Null");
                sb.AppendLine("  } catch {");
                sb.AppendLine("    $trCmd = '\"C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"C:\\Windows\\Setup\\ProjectZero\\RemoveTempSetup.ps1\"'");
                sb.AppendLine("    & C:\\Windows\\System32\\schtasks.exe /create /tn 'ProjectZeroCleanup' /tr $trCmd /sc ONSTART /ru SYSTEM /rl HIGHEST /f 2>&1 | Out-Null");
                sb.AppendLine("  }");
                sb.AppendLine("  Set-Content -LiteralPath $okMarker -Value '1' -Encoding ASCII -ErrorAction SilentlyContinue");
                sb.AppendLine("} else {");
                sb.AppendLine("  Write-Error \"Failed to create verified enabled local account '$targetUser'; keeping '$tempUser' active to prevent lockout.\"");
                sb.AppendLine("}");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(cleanUser))
                {
                    sb.AppendLine("$cur = $env:USERNAME");
                    sb.AppendLine($"if ($cur -and ($cur -ne '{EscapePs(cleanUser)}')) {{");
                    sb.AppendLine($"  Rename-LocalUser -Name $cur -NewName '{EscapePs(cleanUser)}' -ErrorAction SilentlyContinue");
                    sb.AppendLine($"  Set-LocalUser -Name '{EscapePs(cleanUser)}' -FullName '{EscapePs(cleanUser)}' -ErrorAction SilentlyContinue");
                    sb.AppendLine("}");
                    if (!string.IsNullOrEmpty(password))
                    {
                        childEnv = new Dictionary<string, string> { ["PZ_USER_PWD"] = password };
                        sb.AppendLine("$sec = ConvertTo-SecureString $env:PZ_USER_PWD -AsPlainText -Force");
                        sb.AppendLine($"Set-LocalUser -Name '{EscapePs(cleanUser)}' -Password $sec -ErrorAction SilentlyContinue");
                        sb.AppendLine("reg add 'HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon' /v AutoAdminLogon /t REG_SZ /d 0 /f 2>&1 | Out-Null");
                        sb.AppendLine("reg delete 'HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon' /v DefaultPassword /f 2>&1 | Out-Null");
                    }
                }
            }

            if (renamedPc)
            {
                sb.AppendLine($"Rename-Computer -NewName '{EscapePs(cleanPc)}' -Force -ErrorAction SilentlyContinue");
            }

            RunPowerShellFile(sb.ToString(), log, 30000, childEnv);
            try
            {
                createdRealAccount = File.Exists(okMarkerPath);
                if (createdRealAccount) File.Delete(okMarkerPath);
            }
            catch { }
            return (createdRealAccount || !accountRequired, createdRealAccount || renamedPc);
        }

        private static string BuildSystemCleanupScript(string tempAccountName, bool applyCustomIcons)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
            sb.AppendLine($"$temp = '{EscapePs(tempAccountName)}'");
            sb.AppendLine("$userDir = Join-Path $env:SystemDrive \"Users\\$temp\"");
            sb.AppendLine("for ($attempt = 0; $attempt -lt 5; $attempt++) {");
            sb.AppendLine("    Disable-LocalUser -Name $temp -ErrorAction SilentlyContinue");
            sb.AppendLine("    Remove-LocalUser -Name $temp -ErrorAction SilentlyContinue");
            sb.AppendLine("    & C:\\Windows\\System32\\net.exe user $temp /delete 2>&1 | Out-Null");
            sb.AppendLine("    $profRoot = 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ProfileList'");
            sb.AppendLine("    Get-ChildItem -Path $profRoot -ErrorAction SilentlyContinue | ForEach-Object {");
            sb.AppendLine("        $p = (Get-ItemProperty -LiteralPath $_.PSPath -Name ProfileImagePath -ErrorAction SilentlyContinue).ProfileImagePath");
            sb.AppendLine("        if ($p -and $p.TrimEnd('\\') -like \"*\\$temp\") {");
            sb.AppendLine("            Remove-Item -LiteralPath $_.PSPath -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    if (Test-Path $userDir) {");
            sb.AppendLine("        Remove-Item -LiteralPath $userDir -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("        if (Test-Path $userDir) {");
            sb.AppendLine("            & C:\\Windows\\System32\\cmd.exe /c \"rd /s /q `\"$userDir`\"\" 2>&1 | Out-Null");
            sb.AppendLine("            if (Test-Path $userDir) {");
            sb.AppendLine("                Get-CimInstance -ClassName Win32_UserProfile -ErrorAction SilentlyContinue | Where-Object { $_.LocalPath -and ($_.LocalPath.TrimEnd('\\') -like \"*\\$temp\") } | Remove-CimInstance -ErrorAction SilentlyContinue");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    $stillUser = Get-LocalUser -Name $temp -ErrorAction SilentlyContinue");
            sb.AppendLine("    if (-not $stillUser -and -not (Test-Path $userDir)) { break }");
            sb.AppendLine("    Start-Sleep -Seconds 2");
            sb.AppendLine("}");
            sb.AppendLine("try {");
            sb.AppendLine("    # Re-enable deferred tzsync / rgnupdt scheduled tasks directly without WMI task scan");
            sb.AppendLine("    [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Schedule\\TaskCache\\Tree\\Microsoft\\Windows\\Time Zone\\SynchronizeTimeZone', 'Enabled', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
            sb.AppendLine("    & C:\\Windows\\System32\\schtasks.exe /change /tn '\\Microsoft\\Windows\\Time Zone\\SynchronizeTimeZone' /enable 2>&1 | Out-Null");
            sb.AppendLine("    & C:\\Windows\\System32\\schtasks.exe /change /tn '\\Microsoft\\Windows\\International\\Synchronize Language Settings' /enable 2>&1 | Out-Null");
            sb.AppendLine("} catch {}");
            sb.AppendLine("Unregister-ScheduledTask -TaskName 'ProjectZeroCleanup' -Confirm:$false -ErrorAction SilentlyContinue");
            sb.AppendLine("& C:\\Windows\\System32\\schtasks.exe /delete /tn 'ProjectZeroCleanup' /f 2>&1 | Out-Null");
            if (applyCustomIcons)
            {
                sb.AppendLine("try {");
                sb.AppendLine("    $ir = 'C:\\Windows\\Web\\ProjectZero\\Icons'");
                sb.AppendLine(ZeroBuilder.Infrastructure.Servicing.SafeShortcutScript.Function);
                sb.AppendLine("    $wsh = New-Object -ComObject WScript.Shell");
                sb.AppendLine("    foreach ($sl in @(");
                sb.AppendLine("        @{ Path='C:\\Users\\Public\\Desktop\\Microsoft Edge.lnk'; Ico='edge.ico' },");
                sb.AppendLine("        @{ Path='C:\\ProgramData\\Microsoft\\Windows\\Start Menu\\Programs\\Microsoft Edge.lnk'; Ico='edge.ico' }");
                sb.AppendLine("    )) {");
                sb.AppendLine("        $icoFile = Join-Path $ir $sl.Ico");
                sb.AppendLine("        if ((Test-Path $sl.Path) -and (Test-Path $icoFile)) {");
                sb.AppendLine("            Set-PZShortcutIcon $wsh $sl.Path \"$icoFile,0\"");
                sb.AppendLine("        }");
                sb.AppendLine("    }");
                sb.AppendLine("} catch {}");
            }
            sb.AppendLine("Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue");
            return sb.ToString();
        }

        /// <summary>
        /// Silent RunOnce handler invoked via ProjectZeroSetup.exe --finish-first-logon inside
        /// the user's real session with zero PowerShell console flash.
        /// </summary>
        public static void RunFinishFirstLogon()
        {
            string logPath = @"C:\Windows\Setup\Scripts\ProjectZero-Apply.log";
            void Log(string m)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                    File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] [FirstLogon] {m}{Environment.NewLine}", Encoding.UTF8);
                }
                catch { }
            }

            try
            {
                ClearStage2ResumeGuard();
                var plan = LoadPlanOrDefault();
                EnsureExplorerShellRestored();

                string classicFlag = @"C:\Windows\Setup\ProjectZero\.classic-menu";
                bool useClassic = plan.UseClassicContextMenu;
                if (File.Exists(classicFlag))
                {
                    string flagVal = File.ReadAllText(classicFlag).Trim();
                    useClassic = flagVal != "0";
                }
                try { if (File.Exists(classicFlag)) File.Delete(classicFlag); } catch { }

                for (int w = 0; w < 30 && FindWindow("Shell_TrayWnd", null) == IntPtr.Zero; w++)
                {
                    Thread.Sleep(500);
                }
                Thread.Sleep(1500);

                ApplyLiveCurrentUserThemeWallpaperAndIcons(plan, useClassic, Log, waitForExplorerTaskbar: true);
                ApplyUserPrivacySettingsToCurrentUser(plan, Log);
                InstallProjectZeroControlAndShortcuts(plan, Log);

                try
                {
                    if (File.Exists(LocaleChoicePath))
                    {
                        var parts = File.ReadAllText(LocaleChoicePath, Encoding.UTF8).Trim().Split('|');
                        if (parts.Length == 4 && int.TryParse(parts[0], out int geoId))
                        {
                            string ps = BuildInternationalSettingsPowerShell(geoId, parts[1], parts[2], parts[3], copyToSystem: false);
                            RunPowerShellFile(ps, Log, 60000);
                        }
                        File.Delete(LocaleChoicePath);
                    }
                }
                catch { }

                try
                {
                    using (var clipKey = Registry.ClassesRoot.OpenSubKey("ms-screenclip"))
                    {
                        if (clipKey == null)
                        {
                            RunPowerShellFile(
                                "$clipPkg = Get-AppxPackage -AllUsers Microsoft.ScreenSketch -ErrorAction SilentlyContinue | Select-Object -First 1; " +
                                "if ($clipPkg -and $clipPkg.InstallLocation) { $m = Join-Path $clipPkg.InstallLocation 'AppXManifest.xml'; if (Test-Path $m) { Add-AppxPackage -DisableDevelopmentMode -Register $m -ErrorAction SilentlyContinue } }",
                                Log,
                                30000);
                        }
                    }
                }
                catch { }

                Log("Silent first-logon shell & icon refresh completed.");
                LaunchQueuedWingetAppsIfAny(Log);
            }
            catch (Exception ex)
            {
                Log("FinishFirstLogon warn: " + ex.Message);
            }
        }

        private static void ApplyLiveCurrentUserThemeWallpaperAndIcons(SetupPlan plan, bool useClassicMenu, Action<string> log, bool waitForExplorerTaskbar)
        {
            try
            {
                if (plan.ApplyCustomStyle)
                {
                    int lightVal = plan.IsLightTheme ? 1 : 0;
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", lightVal, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", lightVal, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338387Enabled", 0, RegistryValueKind.DWord);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel", "{2cc5ca98-6485-489a-920e-b3e88a6ccce3}", 1, RegistryValueKind.DWord);

                    ApplyAccentColorToHiveRoot("HKEY_CURRENT_USER", plan.AccentColorHex);

                    try { Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", plan.HideWidgetsButton ? 0 : 1, RegistryValueKind.DWord); } catch { }
                    try { Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarMn", plan.HideChatButton ? 0 : 1, RegistryValueKind.DWord); } catch { }

                    if (!string.IsNullOrWhiteSpace(plan.WallpaperPath) && File.Exists(plan.WallpaperPath))
                    {
                        try
                        {
                            string transcoded = Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                @"Microsoft\Windows\Themes\TranscodedWallpaper");
                            if (File.Exists(transcoded)) File.Delete(transcoded);
                        }
                        catch { }

                        Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallpaperStyle", "10", RegistryValueKind.String);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "TileWallpaper", "0", RegistryValueKind.String);
                        Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", plan.WallpaperPath, RegistryValueKind.String);
                        SystemParametersInfo(20, 0, plan.WallpaperPath, 3);
                    }

                    if (plan.ApplyCarbonIcons)
                    {
                        const string ir = @"C:\Windows\Web\ProjectZero\Icons";
                        StripIconZoneIdentifiers(ir);
                        ApplyCarbonIconsToRoot(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID", ir);
                        ApplyCarbonIconsToRoot(@"HKEY_CURRENT_USER\Software\Classes\CLSID", ir);
                        ApplyCarbonProgIdsToClasses(@"HKEY_CURRENT_USER\Software\Classes", ir);
                        ApplyCarbonFolderIniForCurrentUser(ir);

                        if (waitForExplorerTaskbar)
                        {
                            // Wait briefly so Explorer finishes seeding User Pinned\TaskBar shortcuts on first logon
                            string tbDir = Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                            string tbEdge = Path.Combine(tbDir, "Microsoft Edge.lnk");
                            string tbExp = Path.Combine(tbDir, "File Explorer.lnk");
                            for (int w = 0; w < 10 && (!File.Exists(tbEdge) || !File.Exists(tbExp)); w++)
                            {
                                Thread.Sleep(300);
                            }
                        }

                        ApplyShortcutIcons(ir);
                    }
                }

                if (useClassicMenu)
                {
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", "", RegistryValueKind.String);
                }

                SendMessageTimeout((IntPtr)0xFFFF, 0x001A, UIntPtr.Zero, "ImmersiveColorSet", 2, 3000, out _);
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                string ie4 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\ie4uinit.exe");
                if (File.Exists(ie4))
                {
                    RunProcess(ie4, "-show", log, 10000);
                }
            }
            catch (Exception ex)
            {
                log("Live theme/icon apply warn: " + ex.Message);
            }
        }

        public static void LaunchFinishFirstLogonDetached(Action<string>? log = null)
        {
            try
            {
                string selfExe = Assembly.GetExecutingAssembly().Location;
                if (File.Exists(selfExe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = selfExe,
                        Arguments = "--finish-first-logon",
                        UseShellExecute = false
                    });
                    log?.Invoke("Launched detached --finish-first-logon handoff after Explorer start.");
                }
            }
            catch (Exception ex)
            {
                log?.Invoke("FinishFirstLogon launch warn: " + ex.Message);
            }
        }

        public static void LaunchQueuedWingetAppsIfAny(Action<string>? log = null)
        {
            var queuedApps = LoadQueuedWingetApps();
            if (queuedApps.Count == 0) return;
            try
            {
                string selfExe = Assembly.GetExecutingAssembly().Location;
                if (File.Exists(selfExe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = selfExe,
                        Arguments = "--install-apps",
                        UseShellExecute = false
                    });
                    log?.Invoke($"Launched user-session Winget installer for {queuedApps.Count} starter app(s).");
                }
            }
            catch (Exception ex)
            {
                log?.Invoke("Winget runner launch warn: " + ex.Message);
            }
        }

        public static List<string> LoadQueuedWingetApps()
        {
            var result = new List<string>();
            if (!File.Exists(WingetQueuePath)) return result;

            var allowed = SetupCatalog.CreateStarterApps().ToDictionary(a => a.Id, a => a.Id, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var line in File.ReadAllLines(WingetQueuePath, Encoding.UTF8))
                {
                    var trimmed = (line ?? string.Empty).Split('|')[0].Trim();
                    if (trimmed.Equals(ZeroAuraQueueId, StringComparison.OrdinalIgnoreCase) && seen.Add(ZeroAuraQueueId))
                    {
                        result.Add(ZeroAuraQueueId);
                    }
                    else if (allowed.TryGetValue(trimmed, out var canonical) && seen.Add(canonical))
                    {
                        result.Add(canonical);
                    }
                }
            }
            catch { }

            return result;
        }

        private static void StageWingetQueue(SetupPlan plan, IReadOnlyList<string>? selectedIds, Action<string> log)
        {
            try
            {
                var allowed = SetupCatalog.CreateStarterApps().ToDictionary(a => a.Id, a => a.Id, StringComparer.OrdinalIgnoreCase);
                var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (plan?.PinnedWingetVersions != null)
                {
                    foreach (var p in plan.PinnedWingetVersions)
                    {
                        if (!string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Version))
                        {
                            pins[p.Id.Trim()] = p.Version.Trim();
                        }
                    }
                }

                var clean = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (selectedIds != null)
                {
                    foreach (var raw in selectedIds)
                    {
                        var trimmed = (raw ?? string.Empty).Trim();
                        if (trimmed.Equals(ZeroAuraQueueId, StringComparison.OrdinalIgnoreCase) && seen.Add(ZeroAuraQueueId))
                        {
                            clean.Add(ZeroAuraQueueId);
                        }
                        else if (allowed.TryGetValue(trimmed, out var canonical) && seen.Add(canonical))
                        {
                            string? safeVer = pins.TryGetValue(canonical, out var ver) ? SanitizeWingetVersion(ver) : null;
                            if (!string.IsNullOrWhiteSpace(safeVer))
                                clean.Add($"{canonical}|{safeVer}");
                            else
                                clean.Add(canonical);
                        }
                    }
                }

                if (clean.Count > 0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(WingetQueuePath)!);
                    File.WriteAllLines(WingetQueuePath, clean, new UTF8Encoding(false));
                    log($"Queued {clean.Count} Winget starter app(s) for first user desktop session.");
                }
                else if (File.Exists(WingetQueuePath))
                {
                    File.Delete(WingetQueuePath);
                }
            }
            catch (Exception ex)
            {
                log("Winget queue stage warn: " + ex.Message);
            }
        }

        private static Dictionary<string, string> LoadPinnedWingetVersions()
        {
            var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var plan = LoadPlanOrDefault();
                if (plan.PinnedWingetVersions != null)
                {
                    foreach (var p in plan.PinnedWingetVersions)
                    {
                        var safeVer = SanitizeWingetVersion(p.Version);
                        if (!string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(safeVer))
                        {
                            pins[p.Id.Trim()] = safeVer!;
                        }
                    }
                }

                if (File.Exists(WingetQueuePath))
                {
                    foreach (var line in File.ReadAllLines(WingetQueuePath, Encoding.UTF8))
                    {
                        var parts = (line ?? string.Empty).Split('|');
                        var safeVer = parts.Length >= 2 ? SanitizeWingetVersion(parts[1]) : null;
                        if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(safeVer))
                        {
                            pins[parts[0].Trim()] = safeVer!;
                        }
                    }
                }
            }
            catch { }
            return pins;
        }

        private static void InstallProjectZeroControlAndShortcuts(SetupPlan plan, Action<string> log)
        {
            try
            {
                const string srcDir = @"C:\Windows\Setup\ProjectZero";
                const string installDir = @"C:\Program Files\Project Zero";
                Directory.CreateDirectory(installDir);

                foreach (var name in new[] { "ProjectZeroControl.exe", "ProjectZeroControl.exe.config", "Restore-Defaults.ps1", "Restore-Defaults.cmd", "setup-plan.json", "version.json" })
                {
                    string src = Path.Combine(srcDir, name);
                    if (File.Exists(src))
                    {
                        try { File.Copy(src, Path.Combine(installDir, name), overwrite: true); } catch { }
                    }
                }

                string ver = string.IsNullOrWhiteSpace(plan.BuilderVersion) ? "1.6.3" : plan.BuilderVersion.Trim();
                string verFile = Path.Combine(installDir, "version.json");
                if (!File.Exists(verFile))
                {
                    string tint = string.IsNullOrWhiteSpace(plan.IconTintHex) ? "Default" : plan.IconTintHex;
                    string iconPack = plan.ApplyCarbonIcons ? "ProjectZeroMinimal" : "WindowsDefault";
                    File.WriteAllText(
                        verFile,
                        $"{{\"version\":\"{EscapeJson(ver)}\",\"iconPack\":\"{EscapeJson(iconPack)}\",\"iconTintHex\":\"{EscapeJson(tint)}\"}}",
                        new UTF8Encoding(false));
                }

                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "InstalledVersion", ver, RegistryValueKind.String);
                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "IconPack", plan.ApplyCarbonIcons ? "ProjectZeroMinimal" : "WindowsDefault", RegistryValueKind.String);
                Registry.SetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\ProjectZero", "IconTintHex", string.IsNullOrWhiteSpace(plan.IconTintHex) ? "Default" : plan.IconTintHex, RegistryValueKind.String);

                string smDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                    "Project Zero");
                Directory.CreateDirectory(smDir);

                string ctrlExe = Path.Combine(installDir, "ProjectZeroControl.exe");
                if (File.Exists(ctrlExe))
                {
                    CreateShortcut(Path.Combine(smDir, "Project Zero Control.lnk"), ctrlExe, "", ctrlExe, "Update Project Zero, sync icons, and toggle tweaks.");
                }
                string restoreCmd = Path.Combine(installDir, "Restore-Defaults.cmd");
                if (File.Exists(restoreCmd))
                {
                    CreateShortcut(Path.Combine(smDir, "Restore Windows Defaults.lnk"), restoreCmd, "", null, "Restore stock Windows 11 icons and policies.");
                }

                if (plan.ApplyCustomStyle && plan.ApplyCarbonIcons && File.Exists(ctrlExe))
                {
                    RegisterIconSyncTask(ctrlExe, log);
                }
            }
            catch (Exception ex)
            {
                log("InstallControl warn: " + ex.Message);
            }
        }

        private static string EscapeJson(string s) => (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static void CreateShortcut(string lnkPath, string targetPath, string arguments, string? iconPath, string description)
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object? wsh = Activator.CreateInstance(shellType);
                if (wsh == null) return;
                SaveShortcut(shellType, wsh, lnkPath, (t, sc) =>
                {
                    t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { targetPath });
                    if (!string.IsNullOrEmpty(arguments))
                        t.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { arguments });
                    if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
                        t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { iconPath + ",0" });
                    t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
                });
            }
            catch { }
        }

        // A .lnk may be an NTFS hard link into WinSxS, so never save in place: edit a sibling copy
        // (sibling so it keeps the folder's ACL), delete the name, then move the copy in.
        private static void SaveShortcut(Type shellType, object wsh, string lnkPath, Action<Type, object> edit)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(lnkPath)!, "~pz" + Guid.NewGuid().ToString("N") + ".lnk");
            try
            {
                if (File.Exists(lnkPath)) File.Copy(lnkPath, tmp);
                object? sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, wsh, new object[] { tmp });
                if (sc == null) return;
                var t = sc.GetType();
                edit(t, sc);
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                File.Delete(lnkPath);
                try { File.Move(tmp, lnkPath); }
                catch { File.Copy(tmp, lnkPath, true); }
            }
            finally
            {
                // Keep the copy if it is the only one left.
                if (File.Exists(lnkPath) && File.Exists(tmp)) File.Delete(tmp);
            }
        }

        private static void RegisterIconSyncTask(string ctrlExe, Action<string> log)
        {
            try
            {
                string escapedExe = ctrlExe.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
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
                string taskDir = Path.GetDirectoryName(ctrlExe) ?? @"C:\Program Files\Project Zero";
                Directory.CreateDirectory(taskDir);
                string xmlPath = Path.Combine(taskDir, $".pz_iconsync_{Guid.NewGuid():N}.xml");
                try
                {
                    File.WriteAllText(xmlPath, xml, Encoding.Unicode);
                    RunProcess("schtasks.exe", $"/create /tn \"ProjectZeroIconSync\" /xml \"{xmlPath}\" /f", log, 10000);
                }
                finally
                {
                    try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
                }
            }
            catch (Exception ex)
            {
                log("IconSync task warn: " + ex.Message);
            }
        }

        private static string? ResolveWingetPath()
        {
            string localAlias = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\WindowsApps\winget.exe");
            if (File.Exists(localAlias)) return localAlias;

            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathEnv.Split(';'))
            {
                var d = dir.Trim();
                if (string.IsNullOrEmpty(d)) continue;
                var candidate = Path.Combine(d, "winget.exe");
                if (File.Exists(candidate)) return candidate;
            }

            try
            {
                string winApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                if (Directory.Exists(winApps))
                {
                    foreach (var dir in Directory.GetDirectories(winApps, "Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe"))
                    {
                        var candidate = Path.Combine(dir, "winget.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch { }

            return null;
        }

        public static async Task<WingetQueueResult> RunWingetInstallQueueAsync(
            bool previewMode,
            IReadOnlyList<string> appIds,
            Action<int, string, string> reportProgress,
            CancellationToken ct)
        {
            var catalog = SetupCatalog.CreateStarterApps().ToDictionary(a => a.Id, a => a.Name, StringComparer.OrdinalIgnoreCase);
            var cleanIds = new List<string>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in appIds)
            {
                var trimmed = (raw ?? string.Empty).Trim();
                if (trimmed.Equals(ZeroAuraQueueId, StringComparison.OrdinalIgnoreCase) && seenIds.Add(ZeroAuraQueueId))
                {
                    cleanIds.Add(ZeroAuraQueueId);
                }
                else if (catalog.ContainsKey(trimmed) && seenIds.Add(trimmed))
                {
                    cleanIds.Add(trimmed);
                }
            }

            if (cleanIds.Count == 0)
            {
                reportProgress(100, "No starter apps queued", "All set.");
                return new WingetQueueResult { TotalCount = 0, SucceededCount = 0 };
            }

            bool wantZeroAura = cleanIds.Any(id => id.Equals(ZeroAuraQueueId, StringComparison.OrdinalIgnoreCase));
            var wingetIds = cleanIds.Where(id => !id.Equals(ZeroAuraQueueId, StringComparison.OrdinalIgnoreCase)).ToList();

            if (previewMode)
            {
                for (int i = 0; i < cleanIds.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    string id = cleanIds[i];
                    bool isAura = id.Equals(ZeroAuraQueueId, StringComparison.OrdinalIgnoreCase);
                    string name = isAura ? "ZERO AURA" : catalog[id];
                    string detail = isAura
                        ? "Preview mode: download ZeroAura-win-x64.zip (SHA-256 verified)"
                        : $"Preview mode: winget install --id {id} --exact --silent";
                    int pct = (int)Math.Round(((i + 0.5) / cleanIds.Count) * 100.0);
                    reportProgress(pct, $"Installing {name} ({i + 1}/{cleanIds.Count})...", detail);
                    try { await Task.Delay(520, ct).ConfigureAwait(false); } catch { break; }
                }
                if (!ct.IsCancellationRequested)
                {
                    reportProgress(100, "Starter apps ready", $"Installed {cleanIds.Count} app(s) quietly in preview mode.");
                }
                return new WingetQueueResult { TotalCount = cleanIds.Count, SucceededCount = cleanIds.Count };
            }

            var pinnedMap = LoadPinnedWingetVersions();

            return await Task.Run(() =>
            {
                var result = new WingetQueueResult { TotalCount = cleanIds.Count };
                string logPath = @"C:\Windows\Setup\Scripts\ProjectZero-Apply.log";
                void Log(string m)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                        File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] [Winget] {m}{Environment.NewLine}", Encoding.UTF8);
                    }
                    catch { }
                }

                string WriteFallbackScripts(IReadOnlyList<string> idsToWrite)
                {
                    var lines = new List<string> { "@echo off", "echo Installing Project Zero starter apps via Winget..." };
                    foreach (var id in idsToWrite)
                    {
                        lines.Add($"winget.exe install --id \"{id}\" --exact --source winget --silent --accept-package-agreements --accept-source-agreements");
                    }
                    lines.Add("echo.");
                    lines.Add("pause");

                    string primaryPath = @"C:\Program Files\Project Zero\Install-StarterApps.cmd";
                    string[] targets =
                    {
                        primaryPath,
                        @"C:\Windows\Setup\ProjectZero\Install-StarterApps.cmd",
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Install Starter Apps (Project Zero).cmd")
                    };
                    string saved = primaryPath;
                    foreach (var target in targets)
                    {
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            File.WriteAllLines(target, lines, Encoding.ASCII);
                            saved = target;
                        }
                        catch { }
                    }
                    try
                    {
                        string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Project Zero");
                        Directory.CreateDirectory(smDir);
                        CreateShortcut(Path.Combine(smDir, "Install Starter Apps.lnk"), saved, "", null, "Install queued Project Zero starter apps via Winget.");
                    }
                    catch { }
                    return saved;
                }

                try { if (File.Exists(WingetQueuePath)) File.Delete(WingetQueuePath); } catch { }

                reportProgress(4, "Checking internet connection...", "Verifying network reachability before starting Winget installs...");
                bool online = false;
                for (int attempt = 0; attempt < 2 && !online && !ct.IsCancellationRequested; attempt++)
                {
                    if (NetworkInterface.GetIsNetworkAvailable())
                    {
                        try
                        {
                            using (var tcp = new TcpClient())
                            {
                                var t = tcp.ConnectAsync("www.msftconnecttest.com", 80);
                                online = t.Wait(3500, ct) && tcp.Connected;
                            }
                        }
                        catch { online = false; }
                    }
                    if (ct.IsCancellationRequested)
                    {
                        try { if (File.Exists(WingetQueuePath)) File.Delete(WingetQueuePath); } catch { }
                        return result;
                    }
                    if (!online && attempt == 0) Thread.Sleep(2000);
                }

                if (ct.IsCancellationRequested)
                {
                    try { if (File.Exists(WingetQueuePath)) File.Delete(WingetQueuePath); } catch { }
                    return result;
                }

                if (!online)
                {
                    string scriptPath = string.Empty;
                    if (wingetIds.Count > 0)
                    {
                        scriptPath = WriteFallbackScripts(wingetIds);
                    }
                    if (wantZeroAura)
                    {
                        string auraHint = WriteZeroAuraDownloadShortcut();
                        if (string.IsNullOrEmpty(scriptPath)) scriptPath = auraHint;
                    }
                    result.WasOffline = true;
                    result.ScriptPath = scriptPath;
                    Log($"Skipped online installs (offline); winget={wingetIds.Count}, zeroAura={wantZeroAura}, hint={scriptPath}.");
                    reportProgress(0, "No internet connection", wantZeroAura && wingetIds.Count == 0
                        ? "Saved 'Download ZERO AURA.url' to your Desktop."
                        : "Saved retry script to your Desktop and Start Menu -> Project Zero.");
                    return result;
                }

                string? wingetExe = null;
                if (wingetIds.Count > 0)
                {
                    wingetExe = ResolveWingetPath();
                    if (string.IsNullOrEmpty(wingetExe))
                    {
                        RunPowerShellFile(
                            "Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe -ErrorAction SilentlyContinue",
                            Log,
                            20000);
                        wingetExe = ResolveWingetPath();
                    }

                    if (string.IsNullOrEmpty(wingetExe) && !wantZeroAura)
                    {
                        string scriptPath = WriteFallbackScripts(wingetIds);
                        result.ScriptPath = scriptPath;
                        Log("winget.exe unavailable in current session.");
                        reportProgress(100, "Winget not ready yet", "Saved 'Install Starter Apps (Project Zero).cmd' to your Desktop & Start Menu.");
                        return result;
                    }

                    if (!string.IsNullOrEmpty(wingetExe))
                    {
                        reportProgress(8, "Updating Winget catalog...", "Syncing Microsoft Winget package index...");
                        RunWingetSourceUpdate(wingetExe!, Log, ct, reportProgress);
                        if (ct.IsCancellationRequested)
                        {
                            try { if (File.Exists(WingetQueuePath)) File.Delete(WingetQueuePath); } catch { }
                            return result;
                        }
                    }
                }

                int RunSingleWingetInstall(string id, string name, string? pinnedVersion, double sliceStart, double sliceEnd, int idxOneBased)
                {
                    string verArg = !string.IsNullOrWhiteSpace(pinnedVersion) ? $" --version \"{pinnedVersion}\"" : string.Empty;
                    using (var p = new Process())
                    {
                        p.StartInfo = new ProcessStartInfo
                        {
                            FileName = wingetExe!,
                            Arguments = $"install --id \"{id}\"{verArg} --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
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
                        string lastPhase = !string.IsNullOrWhiteSpace(pinnedVersion)
                            ? $"Downloading {name} v{pinnedVersion}..."
                            : $"Downloading {name} package manifest...";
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
                                                    UpdateWingetProgressFromLine(segment, name, ref curSliceFrac, ref lastPhase, ref inSilentInstall, sliceStart, sliceEnd, idxOneBased, cleanIds.Count, reportProgress);
                                                    if (curSliceFrac > prev) lastProgressUpdateUtc = DateTime.UtcNow;
                                                }
                                            }
                                        }
                                        else { line.Append(ch); }
                                    }
                                }
                                if (line.Length > 0)
                                {
                                    string segment = line.ToString().Trim();
                                    lock (progressLock)
                                    {
                                        double prev = curSliceFrac;
                                        UpdateWingetProgressFromLine(segment, name, ref curSliceFrac, ref lastPhase, ref inSilentInstall, sliceStart, sliceEnd, idxOneBased, cleanIds.Count, reportProgress);
                                        if (curSliceFrac > prev) lastProgressUpdateUtc = DateTime.UtcNow;
                                    }
                                }
                            }
                            catch { }
                        });
                        var errTask = p.StandardError.ReadToEndAsync();

                        var deadline = DateTime.UtcNow.AddMinutes(8);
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
                                reportProgress(pctTick, $"Installing {name} ({idxOneBased}/{cleanIds.Count})...", phaseCopy);
                            }
                        }

                        try { outReaderTask.Wait(1000); } catch { }
                        try { errTask.Wait(500); } catch { }
                        return p.HasExited ? p.ExitCode : -1;
                    }
                }

                int installedOk = 0;
                var failedIds = new List<string>();
                bool auraFailed = false;
                double wingetEndPct = wantZeroAura ? 68.0 : 98.0;

                if (wingetIds.Count > 0 && string.IsNullOrEmpty(wingetExe))
                {
                    Log("winget.exe unavailable in current session; deferring Winget starter apps.");
                    failedIds.AddRange(wingetIds);
                }
                else
                {
                    for (int i = 0; i < wingetIds.Count; i++)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            Log("Starter app queue cancelled by user.");
                            break;
                        }

                        string id = wingetIds[i];
                        string name = catalog[id];
                        double sliceStart = 12.0 + ((wingetEndPct - 12.0) * i / wingetIds.Count);
                        double sliceEnd = 12.0 + ((wingetEndPct - 12.0) * (i + 1) / wingetIds.Count);
                        int basePct = (int)Math.Round(sliceStart);

                        if (IsWingetPackageAlreadyInstalled(wingetExe!, id, ct))
                        {
                            Log($"{id} already installed; skipped duplicate install.");
                            installedOk++;
                            reportProgress((int)Math.Round(sliceEnd), $"{name} already installed", $"Skipped duplicate install ({id}).");
                            continue;
                        }

                        string? pinnedVer = pinnedMap.TryGetValue(id, out var pv) ? pv : null;
                        reportProgress(basePct, $"Installing {name} ({i + 1}/{wingetIds.Count})...",
                            !string.IsNullOrWhiteSpace(pinnedVer) ? $"Installing pinned version {pinnedVer}..." : $"Starting Winget silent install ({id})...");

                        try
                        {
                            int exitCode = RunSingleWingetInstall(id, name, pinnedVer, sliceStart, sliceEnd, i + 1);
                            if (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(pinnedVer) &&
                                exitCode != 0 && exitCode != unchecked((int)0x8A15002B))
                            {
                                Log($"WARN: Pinned version '{pinnedVer}' for {id} failed (exit={exitCode}); falling back to latest...");
                                reportProgress(basePct, $"Installing {name} ({i + 1}/{wingetIds.Count})...", $"Pinned v{pinnedVer} unavailable — falling back to latest...");
                                exitCode = RunSingleWingetInstall(id, name, null, sliceStart, sliceEnd, i + 1);
                            }

                            if (!ct.IsCancellationRequested)
                            {
                                Log($"{id} exit={exitCode}");
                                if (exitCode == 0 || exitCode == unchecked((int)0x8A15002B))
                                {
                                    installedOk++;
                                    reportProgress((int)Math.Round(sliceEnd), $"Installed {name}", $"{name} is ready.");
                                }
                                else
                                {
                                    failedIds.Add(id);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Log($"{id} error: {ex.Message}");
                            failedIds.Add(id);
                        }
                    }
                }

                if (wantZeroAura && !ct.IsCancellationRequested)
                {
                    double auraStart = wingetIds.Count > 0 ? 70.0 : 12.0;
                    if (InstallZeroAuraFromGitHub(Log, reportProgress, auraStart, 98.0, ct))
                    {
                        installedOk++;
                    }
                    else
                    {
                        auraFailed = true;
                    }
                }

                result.SucceededCount = installedOk;
                try { if (File.Exists(WingetQueuePath)) File.Delete(WingetQueuePath); } catch { }
                if (!ct.IsCancellationRequested)
                {
                    if (failedIds.Count > 0)
                    {
                        result.ScriptPath = WriteFallbackScripts(failedIds);
                    }
                    if (auraFailed)
                    {
                        string auraHint = WriteZeroAuraDownloadShortcut();
                        if (string.IsNullOrEmpty(result.ScriptPath)) result.ScriptPath = auraHint;
                    }

                    if (failedIds.Count > 0 || auraFailed)
                    {
                        reportProgress(100, $"Installed {installedOk} of {cleanIds.Count} app(s)",
                            auraFailed
                                ? "ZERO AURA could not be installed — shortcut saved to Desktop."
                                : $"{failedIds.Count} failed — retry script saved to Desktop & Start Menu -> Project Zero.");
                    }
                    else
                    {
                        reportProgress(100, wantZeroAura && wingetIds.Count == 0 ? "ZERO AURA ready" : "Starter apps ready",
                            wantZeroAura && wingetIds.Count == 0
                                ? "Installed and launched ZERO AURA (SHA-256 verified)."
                                : $"Completed {installedOk} of {cleanIds.Count} app(s).");
                    }
                }
                return result;
            }, ct).ConfigureAwait(false);
        }

        [DataContract]
        private sealed class GhReleaseDto
        {
            [DataMember(Name = "tag_name")] public string TagName { get; set; } = string.Empty;
            [DataMember(Name = "assets")] public List<GhAssetDto> Assets { get; set; } = new List<GhAssetDto>();
        }

        [DataContract]
        private sealed class GhAssetDto
        {
            [DataMember(Name = "name")] public string Name { get; set; } = string.Empty;
            [DataMember(Name = "browser_download_url")] public string Url { get; set; } = string.Empty;
        }

        private static bool IsTrustedAuraHost(string host)
        {
            return host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
                || host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                || host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        private static HttpResponseMessage GetTrustedGitHub(HttpClient client, string initialUrl, HttpCompletionOption completion, CancellationToken ct)
        {
            string current = initialUrl;
            for (int hop = 0; hop < 5; hop++)
            {
                if (!Uri.TryCreate(current, UriKind.Absolute, out var uri) ||
                    !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !IsTrustedAuraHost(uri.Host))
                {
                    throw new InvalidOperationException("Blocked untrusted redirect host: " + current);
                }

                var resp = client.GetAsync(uri, completion, ct).GetAwaiter().GetResult();
                int code = (int)resp.StatusCode;
                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                {
                    var next = resp.Headers.Location;
                    resp.Dispose();
                    if (next == null) throw new InvalidOperationException("Redirect missing Location header.");
                    current = next.IsAbsoluteUri ? next.AbsoluteUri : new Uri(uri, next).AbsoluteUri;
                    continue;
                }
                return resp;
            }
            throw new InvalidOperationException("Too many redirects while contacting GitHub.");
        }

        private static string WriteZeroAuraDownloadShortcut()
        {
            string desktopUrl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Download ZERO AURA.url");
            try
            {
                File.WriteAllText(desktopUrl, "[InternetShortcut]\r\nURL=" + ZeroAuraReleasesPage + "\r\n", Encoding.ASCII);
            }
            catch { }
            return desktopUrl;
        }

        private static bool InstallZeroAuraFromGitHub(
            Action<string> log,
            Action<int, string, string> reportProgress,
            double sliceStart,
            double sliceEnd,
            CancellationToken ct)
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string workRoot = Path.Combine(localAppData, "ZeroAura");
            string installDir = Path.Combine(localAppData, "Programs", "ZeroAura");
            string tempZip = Path.Combine(workRoot, "dl-" + Guid.NewGuid().ToString("N") + ".zip");

            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Directory.CreateDirectory(workRoot);
                reportProgress((int)Math.Round(sliceStart), "Preparing ZERO AURA...", "Checking latest GitHub release...");

                using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) })
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("ProjectZeroSetup/1.6.3");
                    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

                    GhReleaseDto? release;
                    using (var metaResp = GetTrustedGitHub(client, ZeroAuraLatestApi, HttpCompletionOption.ResponseContentRead, ct))
                    {
                        metaResp.EnsureSuccessStatusCode();
                        using (var ms = metaResp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        {
                            var ser = new DataContractJsonSerializer(typeof(GhReleaseDto));
                            release = ser.ReadObject(ms) as GhReleaseDto;
                        }
                    }

                    if (release?.Assets == null)
                    {
                        log("ZERO AURA: release metadata empty.");
                        return false;
                    }

                    var zipAsset = release.Assets.FirstOrDefault(a => string.Equals(a.Name, "ZeroAura-win-x64.zip", StringComparison.OrdinalIgnoreCase));
                    var sumsAsset = release.Assets.FirstOrDefault(a => string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
                    if (zipAsset == null || sumsAsset == null ||
                        !zipAsset.Url.StartsWith(ZeroAuraReleaseDownloadPrefix, StringComparison.OrdinalIgnoreCase) ||
                        !sumsAsset.Url.StartsWith(ZeroAuraReleaseDownloadPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        log("ZERO AURA: missing ZeroAura-win-x64.zip or SHA256SUMS.txt on latest release.");
                        return false;
                    }

                    string sumsText;
                    using (var sumsResp = GetTrustedGitHub(client, sumsAsset.Url, HttpCompletionOption.ResponseContentRead, ct))
                    {
                        sumsResp.EnsureSuccessStatusCode();
                        sumsText = sumsResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }

                    var hashMatch = Regex.Match(sumsText ?? string.Empty, @"(?m)^([0-9a-fA-F]{64})\s+ZeroAura-win-x64\.zip\s*$");
                    if (!hashMatch.Success)
                    {
                        log("ZERO AURA: SHA256SUMS.txt did not contain a valid ZeroAura-win-x64.zip hash.");
                        return false;
                    }
                    string expectedHash = hashMatch.Groups[1].Value.ToLowerInvariant();

                    double dlEnd = sliceStart + (sliceEnd - sliceStart) * 0.80;
                    using (var dlResp = GetTrustedGitHub(client, zipAsset.Url, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        dlResp.EnsureSuccessStatusCode();
                        long totalBytes = dlResp.Content.Headers.ContentLength ?? -1L;
                        long copied = 0;
                        DateTime lastTick = DateTime.UtcNow;

                        using (var netStream = dlResp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, false))
                        {
                            var buffer = new byte[81920];
                            int read;
                            while ((read = netStream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                fs.Write(buffer, 0, read);
                                copied += read;
                                if ((DateTime.UtcNow - lastTick).TotalMilliseconds >= 200)
                                {
                                    lastTick = DateTime.UtcNow;
                                    double frac = totalBytes > 0 ? Math.Min(1.0, (double)copied / totalBytes) : 0.25;
                                    int pct = (int)Math.Round(sliceStart + frac * (dlEnd - sliceStart));
                                    double doneMb = copied / 1048576.0;
                                    string detail = totalBytes > 0
                                        ? $"{doneMb:F1} MB / {(totalBytes / 1048576.0):F1} MB ({release.TagName})"
                                        : $"{doneMb:F1} MB downloaded ({release.TagName})";
                                    reportProgress(pct, "Downloading ZERO AURA...", detail);
                                }
                            }
                        }
                    }

                    ct.ThrowIfCancellationRequested();
                    reportProgress((int)Math.Round(dlEnd + 2), "Verifying ZERO AURA...", "Checking SHA-256 signature...");
                    string actualHash;
                    using (var fs = File.OpenRead(tempZip))
                    using (var sha = SHA256.Create())
                    {
                        actualHash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", string.Empty).ToLowerInvariant();
                    }

                    if (!actualHash.Equals(expectedHash, StringComparison.Ordinal))
                    {
                        log($"ZERO AURA: SHA-256 mismatch (expected {expectedHash}, got {actualHash}).");
                        return false;
                    }

                    reportProgress((int)Math.Round(dlEnd + 6), "Extracting ZERO AURA...", "Installing per-user to AppData\\Local\\Programs\\ZeroAura...");
                    Directory.CreateDirectory(installDir);
                    string fullRoot = Path.GetFullPath(installDir);
                    if (!fullRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    {
                        fullRoot += Path.DirectorySeparatorChar;
                    }

                    using (var zip = ZipFile.OpenRead(tempZip))
                    {
                        foreach (var entry in zip.Entries)
                        {
                            ct.ThrowIfCancellationRequested();
                            string rawName = entry.FullName ?? string.Empty;
                            string rel = rawName.Replace('/', Path.DirectorySeparatorChar);
                            if (string.IsNullOrEmpty(rel)) continue;
                            string destPath = Path.GetFullPath(Path.Combine(fullRoot, rel));
                            if (!destPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new InvalidOperationException("Blocked Zip Slip path: " + rawName);
                            }
                            if (rawName.EndsWith("/", StringComparison.Ordinal) || rawName.EndsWith("\\", StringComparison.Ordinal))
                            {
                                Directory.CreateDirectory(destPath);
                                continue;
                            }
                            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                            entry.ExtractToFile(destPath, overwrite: true);
                        }
                    }

                    string mainExe = Path.Combine(installDir, "ZeroAuraPersonalization.exe");
                    string firstRunExe = Path.Combine(installDir, "ZeroAuraFirstRun.exe");
                    if (File.Exists(mainExe))
                    {
                        string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                        Directory.CreateDirectory(smDir);
                        CreateShortcut(Path.Combine(smDir, "ZERO AURA.lnk"), mainExe, "", null, "ZERO AURA desktop companion.");
                    }

                    string launchExe = File.Exists(firstRunExe) ? firstRunExe : mainExe;
                    if (File.Exists(launchExe))
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = launchExe,
                            WorkingDirectory = installDir,
                            UseShellExecute = true
                        });
                    }

                    log($"ZERO AURA {release.TagName} installed to {installDir} (SHA-256 {actualHash}).");
                    reportProgress((int)Math.Round(sliceEnd), "ZERO AURA ready", $"Installed {release.TagName} (SHA-256 verified).");
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                log("ZERO AURA download cancelled by user.");
                return false;
            }
            catch (Exception ex)
            {
                log("ZERO AURA install error: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        private static bool IsWingetPackageAlreadyInstalled(string wingetExe, string packageId, CancellationToken ct)
        {
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo
                    {
                        FileName = wingetExe,
                        Arguments = $"list --id \"{packageId}\" --exact --accept-source-agreements --disable-interactivity",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    p.Start();
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    _ = p.StandardError.ReadToEndAsync();

                    var deadline = DateTime.UtcNow.AddSeconds(15);
                    while (!p.WaitForExit(150))
                    {
                        if (ct.IsCancellationRequested || DateTime.UtcNow > deadline)
                        {
                            KillProcessTree(p);
                            return false;
                        }
                    }

                    if (!p.HasExited || p.ExitCode != 0) return false;
                    string output = outTask.Result ?? string.Empty;
                    return output.IndexOf(packageId, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void RunWingetSourceUpdate(string wingetExe, Action<string> log, CancellationToken ct, Action<int, string, string>? reportProgress = null)
        {
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo
                    {
                        FileName = wingetExe,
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

                    var deadline = DateTime.UtcNow.AddSeconds(90);
                    var lastTick = DateTime.UtcNow;
                    int tickPct = 8;
                    while (!p.WaitForExit(300))
                    {
                        if (ct.IsCancellationRequested || DateTime.UtcNow > deadline)
                        {
                            KillProcessTree(p);
                            break;
                        }
                        if (reportProgress != null && tickPct < 11 && (DateTime.UtcNow - lastTick).TotalSeconds >= 2.5)
                        {
                            lastTick = DateTime.UtcNow;
                            tickPct++;
                            reportProgress(tickPct, "Updating Winget catalog...", "Syncing Microsoft Winget package index...");
                        }
                    }

                    if (!ct.IsCancellationRequested && p.HasExited)
                    {
                        log($"winget source update exit={p.ExitCode}");
                    }
                }
            }
            catch (Exception ex)
            {
                log("winget source update warn: " + ex.Message);
            }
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

        public static bool TryExtractWingetDownloadProgress(string text, out int pct, out string? sizeLabel)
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

            return TryExtractPercent(text, out pct);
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
            reportProgress(pct, $"Installing {appName} ({indexOneBased}/{totalApps})...", lastPhase);
        }

        private static bool TryExtractPercent(string text, out int pct)
        {
            pct = 0;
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

            try
            {
                if (!process.HasExited) process.Kill();
            }
            catch { }
        }

        private static void ApplyShortcutIcons(string ir)
        {
            if (string.IsNullOrWhiteSpace(ir)) return;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object? wsh = Activator.CreateInstance(shellType);
                if (wsh == null) return;

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                string commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                string userPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

                var mappings = new (string IcoPath, string[] LnkPaths)[]
                {
                    (Path.Combine(ir, "explorer.ico"), new[]
                    {
                        Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\File Explorer.lnk"),
                        Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\File Explorer.lnk")
                    }),
                    (Path.Combine(ir, "control-panel.ico"), new[]
                    {
                        Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\System Tools\Control Panel.lnk")
                    }),
                    (Path.Combine(ir, "edge.ico"), new[]
                    {
                        Path.Combine(publicDesktop, "Microsoft Edge.lnk"),
                        Path.Combine(userDesktop, "Microsoft Edge.lnk"),
                        Path.Combine(commonPrograms, "Microsoft Edge.lnk"),
                        Path.Combine(userPrograms, "Microsoft Edge.lnk"),
                        Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Microsoft Edge.lnk")
                    })
                };

                foreach (var m in mappings)
                {
                    if (!File.Exists(m.IcoPath)) continue;
                    foreach (var lnk in m.LnkPaths)
                    {
                        if (string.IsNullOrWhiteSpace(lnk) || !File.Exists(lnk)) continue;
                        try
                        {
                            SaveShortcut(shellType, wsh, lnk, (t, sc) =>
                                t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { $"{m.IcoPath},0" }));
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private static void ApplyAccentColorToHiveRoot(string hiveRoot, string hex)
        {
            if (!TryHexToAbgrInt32(hex, out int abgr) ||
                !TryHexToArgbInt32(hex, out int argb) ||
                !TryBuildAccentPaletteBytes(hex, out byte[] palette))
            {
                return;
            }

            Registry.SetValue($@"{hiveRoot}\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "ColorPrevalence", 0, RegistryValueKind.DWord);
            Registry.SetValue($@"{hiveRoot}\Software\Microsoft\Windows\DWM", "AccentColor", abgr, RegistryValueKind.DWord);
            Registry.SetValue($@"{hiveRoot}\Software\Microsoft\Windows\DWM", "ColorizationColor", argb, RegistryValueKind.DWord);
            Registry.SetValue($@"{hiveRoot}\Software\Microsoft\Windows\DWM", "ColorizationAfterglow", argb, RegistryValueKind.DWord);
            Registry.SetValue($@"{hiveRoot}\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentColorMenu", abgr, RegistryValueKind.DWord);
            Registry.SetValue($@"{hiveRoot}\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "StartColorMenu", abgr, RegistryValueKind.DWord);
            Registry.SetValue($@"{hiveRoot}\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", palette, RegistryValueKind.Binary);
        }

        private static bool TryParseHexRgb(string hex, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (string.IsNullOrWhiteSpace(hex) || hex.Equals("Default", StringComparison.OrdinalIgnoreCase)) return false;
            var clean = hex.Trim().TrimStart('#');
            if (clean.Length != 6) return false;
            if (!uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, null, out uint rgb)) return false;
            r = (byte)((rgb >> 16) & 0xFF);
            g = (byte)((rgb >> 8) & 0xFF);
            b = (byte)(rgb & 0xFF);
            return true;
        }

        private static bool TryHexToAbgrInt32(string hex, out int abgr)
        {
            abgr = 0;
            if (!TryParseHexRgb(hex, out byte r, out byte g, out byte b)) return false;
            uint packed = 0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | r;
            abgr = unchecked((int)packed);
            return true;
        }

        private static bool TryHexToArgbInt32(string hex, out int argb)
        {
            argb = 0;
            if (!TryParseHexRgb(hex, out byte r, out byte g, out byte b)) return false;
            uint packed = 0xC4000000u | ((uint)r << 16) | ((uint)g << 8) | b;
            argb = unchecked((int)packed);
            return true;
        }

        private static bool TryBuildAccentPaletteBytes(string hex, out byte[] palette)
        {
            palette = Array.Empty<byte>();
            if (!TryParseHexRgb(hex, out byte r, out byte g, out byte b)) return false;
            double[] shifts = { 0.68, 0.48, 0.28, 0.0, -0.16, -0.34, -0.54, -0.72 };
            byte[] bytes = new byte[32];
            for (int i = 0; i < 8; i++)
            {
                double f = shifts[i];
                byte sr, sg, sb;
                if (f >= 0)
                {
                    sr = (byte)Math.Max(0, Math.Min(255, Math.Round(r + (255 - r) * f)));
                    sg = (byte)Math.Max(0, Math.Min(255, Math.Round(g + (255 - g) * f)));
                    sb = (byte)Math.Max(0, Math.Min(255, Math.Round(b + (255 - b) * f)));
                }
                else
                {
                    double scale = 1.0 + f;
                    sr = (byte)Math.Max(0, Math.Min(255, Math.Round(r * scale)));
                    sg = (byte)Math.Max(0, Math.Min(255, Math.Round(g * scale)));
                    sb = (byte)Math.Max(0, Math.Min(255, Math.Round(b * scale)));
                }

                int off = i * 4;
                bytes[off] = sr;
                bytes[off + 1] = sg;
                bytes[off + 2] = sb;
                bytes[off + 3] = 0x00;
            }

            palette = bytes;
            return true;
        }

        public static void RestartExplorer()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("explorer"))
                {
                    try { p.Kill(); } catch { }
                }
                Process.Start("explorer.exe");
            }
            catch { }
        }

        public static void RebootNow()
        {
            EnsureExplorerShellRestored();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RebootingMarkerPath)!);
                File.WriteAllText(RebootingMarkerPath, DateTime.UtcNow.ToString("O"), Encoding.UTF8);
            }
            catch { }
            try
            {
                string shutdownExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\shutdown.exe");
                if (!File.Exists(shutdownExe)) shutdownExe = "shutdown.exe";
                Process.Start(new ProcessStartInfo
                {
                    FileName = shutdownExe,
                    Arguments = "/r /t 1 /f /d p:2:4",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch { }
        }

        private static void RunPowerShellFile(string script, Action<string> log, int timeoutMs, IReadOnlyDictionary<string, string>? envVars = null)
        {
            if (string.IsNullOrWhiteSpace(script)) return;
            string psPath = Path.Combine(Path.GetTempPath(), $"pz_step_{Guid.NewGuid():N}.ps1");
            try
            {
                File.WriteAllText(psPath, script, new UTF8Encoding(true));
                string psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(psExe)) psExe = "powershell.exe";
                RunProcess(psExe, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{psPath}\"", log, timeoutMs, envVars);
            }
            catch (Exception ex)
            {
                log("RunPowerShellFile warn: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(psPath)) File.Delete(psPath); } catch { }
            }
        }

        private static void RunProcess(string file, string args, Action<string> log, int timeoutMs, IReadOnlyDictionary<string, string>? envVars = null)
        {
            try
            {
                var errSb = new StringBuilder();
                using (var p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo
                    {
                        FileName = file,
                        Arguments = args,
                        UseShellExecute = false,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    if (envVars != null)
                    {
                        foreach (var kv in envVars) p.StartInfo.EnvironmentVariables[kv.Key] = kv.Value;
                    }
                    p.ErrorDataReceived += (_, e) =>
                    {
                        if (!string.IsNullOrWhiteSpace(e.Data))
                        {
                            lock (errSb) { errSb.AppendLine(e.Data); }
                        }
                    };
                    p.Start();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        log($"{file} timed out after {timeoutMs}ms.");
                    }
                    else
                    {
                        p.WaitForExit();
                        string err;
                        lock (errSb) { err = errSb.ToString().Trim(); }
                        if (!string.IsNullOrEmpty(err))
                        {
                            log($"{Path.GetFileName(file)} stderr (exit {p.ExitCode}): {err}");
                        }
                        else if (p.ExitCode != 0)
                        {
                            log($"{Path.GetFileName(file)} exited with code {p.ExitCode}.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                log($"{file} warn: {ex.Message}");
            }
        }

        private static string EscapePs(string s) => (s ?? string.Empty).Replace("'", "''");
    }
}
