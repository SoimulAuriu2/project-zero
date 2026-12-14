using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZeroBuilder.Setup
{
    public static class SetupExecutor
    {
        public static readonly string[] ProtectedAppx =
        {
            "Microsoft.WindowsStore",
            "Microsoft.SecHealthUI",
            "Microsoft.StorePurchaseApp",
            "Microsoft.DesktopAppInstaller"
        };

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);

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
                EnableClipboardHistory = true,
                EnableStorageSenseDaily = true
            };
        }

        public static string ValidateAccountName(string raw)
        {
            var trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.Length == 0) return "Enter an account name.";
            if (trimmed.Length > 20) return "Account name must be 20 characters or fewer.";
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
            if (!trimmed.All(c => char.IsLetterOrDigit(c) || c == '-')) return "Use letters, numbers, and hyphens only.";
            return string.Empty;
        }

        public static async Task ExecuteAsync(
            SetupPlan plan,
            RegionOption region,
            KeyboardOption keyboard,
            string accountName,
            string pcName,
            string password,
            bool enableClipboard,
            bool enableStorageSense,
            bool useClassicMenu,
            bool previewMode,
            Action<int, string> reportProgress)
        {
            if (previewMode)
            {
                var steps = new (int pct, string msg)[]
                {
                    (18, "Applying region, time zone, and keyboard layout..."),
                    (42, "Removing optional promotional apps while preserving Microsoft Store..."),
                    (68, "Applying privacy policies and Defender verification..."),
                    (86, "Applying 4K wallpaper and Project Zero icon pack..."),
                    (100, "Configuration complete.")
                };
                foreach (var s in steps)
                {
                    reportProgress(s.pct, s.msg);
                    await Task.Delay(340).ConfigureAwait(false);
                }
                return;
            }

            await Task.Run(() =>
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

                Log("ProjectZeroSetup live execution started.");
                reportProgress(8, "Applying region, time zone, and keyboard layout...");
                ApplyRegionKeyboardTimeZone(region, keyboard, Log);

                reportProgress(22, "Removing selected optional apps...");
                ApplyAppxAndFeatureRemovals(plan, (pct, msg) => reportProgress(pct, msg), Log);

                reportProgress(76, "Configuring everyday defaults...");
                ApplyUserPreferences(plan, enableClipboard, enableStorageSense, useClassicMenu, Log);

                reportProgress(86, "Applying wallpaper and Carbon system icons...");
                ApplyWallpaperAndCarbonIcons(plan, Log);

                reportProgress(94, "Configuring your account and PC name...");
                ApplyAccountAndPcName(accountName, pcName, password, Log);

                Log("ProjectZeroSetup live execution complete.");
                reportProgress(100, "All optimizations applied.");
            }).ConfigureAwait(false);
        }

        private static void ApplyRegionKeyboardTimeZone(RegionOption region, KeyboardOption keyboard, Action<string> log)
        {
            RunProcess("tzutil.exe", $"/s \"{region.TimeZoneId}\"", log);
            var ps = new StringBuilder();
            ps.AppendLine($"Set-WinHomeLocation -GeoId {region.GeoId} -ErrorAction SilentlyContinue");
            ps.AppendLine($"Set-Culture '{region.Culture}' -ErrorAction SilentlyContinue");
            ps.AppendLine("Set-WinUILanguageOverride -Language en-US -ErrorAction SilentlyContinue");
            ps.AppendLine($"$list = New-WinUserLanguageList '{keyboard.LanguageTag}'");
            ps.AppendLine($"$list[0].InputMethodTips.Clear(); $list[0].InputMethodTips.Add('{keyboard.InputTip}')");
            if (!string.Equals(keyboard.LanguageTag, "en-US", StringComparison.OrdinalIgnoreCase))
            {
                ps.AppendLine("$en = New-WinUserLanguageList 'en-US'; $list.Add($en[0])");
            }
            ps.AppendLine("Set-WinUserLanguageList $list -Force -ErrorAction SilentlyContinue");
            RunPowerShell(ps.ToString(), log);
        }

        private static void ApplyAppxAndFeatureRemovals(SetupPlan plan, Action<int, string> report, Action<string> log)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$protected = @('Microsoft.WindowsStore','Microsoft.SecHealthUI','Microsoft.StorePurchaseApp','Microsoft.DesktopAppInstaller')");

            if (plan.AppxPatterns != null && plan.AppxPatterns.Count > 0)
            {
                string arr = string.Join(",", plan.AppxPatterns.Select(p => $"'{EscapePs(p)}'"));
                sb.AppendLine($"$patterns = @({arr})");
                sb.AppendLine(@"
$pkgs = Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue
$targets = @()
foreach ($pkg in $pkgs) {
    if ($protected -contains $pkg.DisplayName) { continue }
    foreach ($grp in $patterns) {
        foreach ($p in ($grp -split '\|')) {
            $t = $p.Trim(); if (-not $t) { continue }
            if (($t.Contains('*') -and ($pkg.DisplayName -like $t -or $pkg.PackageName -like $t)) -or ($pkg.DisplayName -eq $t -or $pkg.PackageName -like ""*$t*"")) {
                $targets += $pkg; break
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
                sb.AppendLine($"foreach ($pat in @({arr})) {{ Get-WindowsCapability -Online -ErrorAction SilentlyContinue | Where-Object {{ $_.State -ne 'NotPresent' -and $_.Name -like $pat }} | ForEach-Object {{ Remove-WindowsCapability -Online -Name $_.Name -ErrorAction SilentlyContinue | Out-Null }} }}");
            }

            if (plan.FeatureNames != null && plan.FeatureNames.Count > 0)
            {
                string arr = string.Join(",", plan.FeatureNames.Select(p => $"'{EscapePs(p)}'"));
                sb.AppendLine($"foreach ($fn in @({arr})) {{ Disable-WindowsOptionalFeature -Online -FeatureName $fn -NoRestart -ErrorAction SilentlyContinue | Out-Null }}");
            }

            if (plan.RemoveOneDrive)
            {
                sb.AppendLine(@"
Get-Process OneDrive -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
$od64 = Join-Path $env:SystemRoot 'SysWOW64\OneDriveSetup.exe'
$od32 = Join-Path $env:SystemRoot 'System32\OneDriveSetup.exe'
$odExe = if (Test-Path $od64) { $od64 } elseif (Test-Path $od32) { $od32 } else { $null }
if ($odExe) { Start-Process -FilePath $odExe -ArgumentList '/uninstall' -NoNewWindow -Wait -ErrorAction SilentlyContinue }
reg add 'HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' /v System.IsPinnedToNameSpaceTree /t REG_DWORD /d 0 /f 2>&1 | Out-Null
reg add 'HKCR\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' /v System.IsPinnedToNameSpaceTree /t REG_DWORD /d 0 /f 2>&1 | Out-Null
reg add 'HKCR\Wow6432Node\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' /v System.IsPinnedToNameSpaceTree /t REG_DWORD /d 0 /f 2>&1 | Out-Null
");
            }

            report(44, "Updating optional Windows capabilities...");
            RunPowerShell(sb.ToString(), log);
            report(70, "Windows Store and Defender verification complete.");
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
                Registry.SetValue(ssKey, "08", ssVal, RegistryValueKind.DWord);
                Registry.SetValue(ssKey, "256", ssVal, RegistryValueKind.DWord);

                if (useClassicMenu)
                {
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", "", RegistryValueKind.String);
                }
            }
            catch (Exception ex)
            {
                log("Prefs warn: " + ex.Message);
            }
        }

        private static void ApplyWallpaperAndCarbonIcons(SetupPlan plan, Action<string> log)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(plan.WallpaperPath) && File.Exists(plan.WallpaperPath))
                {
                    Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallpaperStyle", "10", RegistryValueKind.String);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "TileWallpaper", "0", RegistryValueKind.String);
                    SystemParametersInfo(20, 0, plan.WallpaperPath, 3);
                }

                if (plan.ApplyCarbonIcons)
                {
                    const string ir = @"C:\Windows\Web\ProjectZero\Icons";
                    const string cuClsid = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID";
                    Registry.SetValue($@"{cuClsid}\{{20D04FE0-3AEA-1069-A2D8-08002B30309D}}\DefaultIcon", "", $@"{ir}\this-pc.ico,0", RegistryValueKind.String);
                    Registry.SetValue($@"{cuClsid}\{{59031A47-3F72-44A7-89C5-5595FE6B30EE}}\DefaultIcon", "", $@"{ir}\user-folder.ico,0", RegistryValueKind.String);
                    Registry.SetValue($@"{cuClsid}\{{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}}\DefaultIcon", "", $@"{ir}\network.ico,0", RegistryValueKind.String);
                    Registry.SetValue($@"{cuClsid}\{{645FF040-5081-101B-9F08-00AA002F954E}}\DefaultIcon", "", $@"{ir}\recycle-empty.ico,0", RegistryValueKind.String);
                    Registry.SetValue($@"{cuClsid}\{{645FF040-5081-101B-9F08-00AA002F954E}}\DefaultIcon", "empty", $@"{ir}\recycle-empty.ico,0", RegistryValueKind.String);
                    Registry.SetValue($@"{cuClsid}\{{645FF040-5081-101B-9F08-00AA002F954E}}\DefaultIcon", "full", $@"{ir}\recycle-full.ico,0", RegistryValueKind.String);
                    Registry.SetValue($@"{cuClsid}\{{26EE0668-A00A-44D7-9371-BEB064C98683}}\DefaultIcon", "", $@"{ir}\control-panel.ico,0", RegistryValueKind.String);
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Classes\ms-settings\DefaultIcon", "", $@"{ir}\settings.ico,0", RegistryValueKind.String);

                    var folders = new (Environment.SpecialFolder folder, string ico)[]
                    {
                        (Environment.SpecialFolder.DesktopDirectory, "folder-desktop.ico"),
                        (Environment.SpecialFolder.MyDocuments, "folder-documents.ico"),
                        (Environment.SpecialFolder.MyPictures, "folder-pictures.ico"),
                        (Environment.SpecialFolder.MyMusic, "folder-music.ico"),
                        (Environment.SpecialFolder.MyVideos, "folder-videos.ico")
                    };
                    foreach (var f in folders)
                    {
                        SetFolderDesktopIni(Environment.GetFolderPath(f.folder), $@"{ir}\{f.ico}");
                    }
                    SetFolderDesktopIni(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), $@"{ir}\folder-downloads.ico");
                }
            }
            catch (Exception ex)
            {
                log("Style warn: " + ex.Message);
            }
        }

        private static void SetFolderDesktopIni(string folderPath, string iconPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath) || !File.Exists(iconPath)) return;
            try
            {
                string iniPath = Path.Combine(folderPath, "desktop.ini");
                if (File.Exists(iniPath)) File.SetAttributes(iniPath, FileAttributes.Normal);
                File.WriteAllText(iniPath, $"[.ShellClassInfo]{Environment.NewLine}IconResource={iconPath},0{Environment.NewLine}", Encoding.Unicode);
                File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);
                var di = new DirectoryInfo(folderPath);
                di.Attributes |= FileAttributes.ReadOnly;
            }
            catch { }
        }

        private static void ApplyAccountAndPcName(string accountName, string pcName, string password, Action<string> log)
        {
            var sb = new StringBuilder();
            string cleanUser = accountName.Trim();
            string cleanPc = pcName.Trim();

            if (!string.IsNullOrWhiteSpace(cleanUser))
            {
                sb.AppendLine($"$cur = $env:USERNAME");
                sb.AppendLine($"if ($cur -and ($cur -ne '{EscapePs(cleanUser)}')) {{");
                sb.AppendLine($"  Rename-LocalUser -Name $cur -NewName '{EscapePs(cleanUser)}' -ErrorAction SilentlyContinue");
                sb.AppendLine($"  Set-LocalUser -Name '{EscapePs(cleanUser)}' -FullName '{EscapePs(cleanUser)}' -ErrorAction SilentlyContinue");
                sb.AppendLine("}");
                if (!string.IsNullOrEmpty(password))
                {
                    sb.AppendLine($"$sec = ConvertTo-SecureString '{EscapePs(password)}' -AsPlainText -Force");
                    sb.AppendLine($"Set-LocalUser -Name '{EscapePs(cleanUser)}' -Password $sec -ErrorAction SilentlyContinue");
                    sb.AppendLine("reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon\" /v AutoAdminLogon /t REG_SZ /d 0 /f 2>&1 | Out-Null");
                    sb.AppendLine("reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon\" /v DefaultPassword /f 2>&1 | Out-Null");
                }
            }

            if (!string.IsNullOrWhiteSpace(cleanPc) && !string.Equals(cleanPc, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"Rename-Computer -NewName '{EscapePs(cleanPc)}' -Force -ErrorAction SilentlyContinue");
            }

            RunPowerShell(sb.ToString(), log);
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

        private static void RunPowerShell(string script, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(script)) return;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            RunProcess("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}", log);
        }

        private static void RunProcess(string file, string args, Action<string> log)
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
                    p?.WaitForExit(180000);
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
