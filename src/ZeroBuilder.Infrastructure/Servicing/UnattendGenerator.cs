using System.Xml.Linq;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Generates a standards-compliant Windows 11 24H2/26H2 autounattend.xml supporting:
/// - Optional LabConfig hardware bypasses in windowsPE (TPM, SecureBoot, RAM, CPU, Storage)
/// - Default ComputerName ('ProjectZero') + fast specialize setup + BypassNRO
/// - Reliable oobeSystem loop-prevention tags (HideOnlineAccountScreens, HideEULAPage, ProtectYourPC=3)
/// - FirstLogonCommands launching the always-enabled Project Zero interactive setup UI.
/// </summary>
public static class UnattendGenerator
{
    private static readonly XNamespace UnattendNs = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace WcmNs = "http://schemas.microsoft.com/WMIConfig/2002/State";

    public static string GenerateAutounattendXml(StyleAndOobeSettings settings) =>
        GenerateAutounattendXml(settings, includeSpecializeSetupScript: false);

    public static string GenerateAutounattendXml(
        StyleAndOobeSettings? settings,
        bool includeSpecializeSetupScript,
        bool? includeFirstBootSetup = null,
        string? architecture = null,
        string? uiLanguage = null)
    {
        var effective = settings ?? new StyleAndOobeSettings();
        bool emitFirstBoot = includeFirstBootSetup ?? includeSpecializeSetupScript;
        var wantsFirstBootLocal = effective.AccountMode == AccountSetupMode.ProjectZeroFirstBootSetup;
        string procArch = NormalizeArch(architecture);
        string lang = string.IsNullOrWhiteSpace(uiLanguage) ? "en-US" : uiLanguage.Trim();

        if (!wantsFirstBootLocal && !includeSpecializeSetupScript && !emitFirstBoot && !effective.BypassHardwareRequirements)
        {
            throw new InvalidOperationException("autounattend.xml generation requested with no setup actions enabled.");
        }

        var unattendRoot = new XElement(UnattendNs + "unattend",
            new XAttribute(XNamespace.Xmlns + "wcm", WcmNs.NamespaceName));

        // 1. windowsPE pass: Rufus/Tiny11 LabConfig hardware requirement bypasses (when user enabled)
        if (effective.BypassHardwareRequirements)
        {
            string[] checks = ["BypassTPMCheck", "BypassSecureBootCheck", "BypassRAMCheck", "BypassCPUCheck", "BypassStorageCheck"];
            var runSync = new XElement(UnattendNs + "RunSynchronous");
            for (var i = 0; i < checks.Length; i++)
            {
                runSync.Add(new XElement(UnattendNs + "RunSynchronousCommand",
                    new XAttribute(WcmNs + "action", "add"),
                    new XElement(UnattendNs + "Order", (i + 1).ToString()),
                    new XElement(UnattendNs + "Path", $@"reg add HKLM\System\Setup\LabConfig /v {checks[i]} /t REG_DWORD /d 1 /f")));
            }

            unattendRoot.Add(new XElement(UnattendNs + "settings",
                new XAttribute("pass", "windowsPE"),
                new XElement(UnattendNs + "component",
                    new XAttribute("name", "Microsoft-Windows-Setup"),
                    new XAttribute("processorArchitecture", procArch),
                    new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                    new XAttribute("language", "neutral"),
                    new XAttribute("versionScope", "nonSxS"),
                    runSync)));
        }

        // 2. specialize pass: PC Name (default 'ProjectZero') + fast registry-only setup script
        var computerName = SanitizeComputerName(effective.ComputerName);
        if (!string.IsNullOrWhiteSpace(computerName) || includeSpecializeSetupScript)
        {
            var specPass = new XElement(UnattendNs + "settings", new XAttribute("pass", "specialize"));

            if (!string.IsNullOrWhiteSpace(computerName))
            {
                var shellComp = new XElement(UnattendNs + "component",
                    new XAttribute("name", "Microsoft-Windows-Shell-Setup"),
                    new XAttribute("processorArchitecture", procArch),
                    new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                    new XAttribute("language", "neutral"),
                    new XAttribute("versionScope", "nonSxS"),
                    new XElement(UnattendNs + "ComputerName", computerName));

                // Preserve user's chosen timezone in Microsoft Online OOBE; set UTC baseline for offline first-boot setup (which sets real timezone in UI)
                if (wantsFirstBootLocal)
                {
                    shellComp.Add(new XElement(UnattendNs + "TimeZone", "UTC"));
                }

                specPass.Add(shellComp);
            }

            if (emitFirstBoot)
            {
                var runSync = new XElement(UnattendNs + "RunSynchronous",
                    new XElement(UnattendNs + "RunSynchronousCommand",
                        new XAttribute(WcmNs + "action", "add"),
                        new XElement(UnattendNs + "Order", "1"),
                        new XElement(UnattendNs + "Path", @"reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE /v BypassNRO /t REG_DWORD /d 1 /f"),
                        new XElement(UnattendNs + "Description", "Enable offline OOBE fallback")),
                    new XElement(UnattendNs + "RunSynchronousCommand",
                        new XAttribute(WcmNs + "action", "add"),
                        new XElement(UnattendNs + "Order", "2"),
                        new XElement(UnattendNs + "Path", @"reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System /v EnableFirstLogonAnimation /t REG_DWORD /d 0 /f"),
                        new XElement(UnattendNs + "Description", "Skip slow first-logon welcome animation")),
                    new XElement(UnattendNs + "RunSynchronousCommand",
                        new XAttribute(WcmNs + "action", "add"),
                        new XElement(UnattendNs + "Order", "3"),
                        new XElement(UnattendNs + "Path", @"reg add HKLM\SOFTWARE\Policies\Microsoft\Windows\OOBE /v DisablePrivacyExperience /t REG_DWORD /d 1 /f"),
                        new XElement(UnattendNs + "Description", "Disable stock OOBE privacy prompt")),
                    new XElement(UnattendNs + "RunSynchronousCommand",
                        new XAttribute(WcmNs + "action", "add"),
                        new XElement(UnattendNs + "Order", "4"),
                        new XElement(UnattendNs + "Path", @"reg add HKLM\SYSTEM\CurrentControlSet\Control\BitLocker /v PreventDeviceEncryption /t REG_DWORD /d 1 /f"),
                        new XElement(UnattendNs + "Description", "Prevent silent automatic BitLocker encryption on install")));

                if (includeSpecializeSetupScript)
                {
                    runSync.Add(new XElement(UnattendNs + "RunSynchronousCommand",
                        new XAttribute(WcmNs + "action", "add"),
                        new XElement(UnattendNs + "Order", "5"),
                        new XElement(UnattendNs + "Path", @"C:\Windows\System32\conhost.exe --headless C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NonInteractive -NoProfile -ExecutionPolicy Bypass -File C:\Windows\Setup\Scripts\ProjectZero-Specialize.ps1"),
                        new XElement(UnattendNs + "Description", "Apply PROJECT ZERO policies, defaults & icons")));
                }

                specPass.Add(new XElement(UnattendNs + "component",
                    new XAttribute("name", "Microsoft-Windows-Deployment"),
                    new XAttribute("processorArchitecture", procArch),
                    new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                    new XAttribute("language", "neutral"),
                    new XAttribute("versionScope", "nonSxS"),
                    runSync));
            }

            unattendRoot.Add(specPass);
        }

        // 3. oobeSystem pass: offline temporary account + bypass OR Microsoft Online OOBE + FirstLogonCommands
        if (wantsFirstBootLocal || emitFirstBoot)
        {
            var oobePass = new XElement(UnattendNs + "settings", new XAttribute("pass", "oobeSystem"));

            if (wantsFirstBootLocal)
            {
                oobePass.Add(new XElement(UnattendNs + "component",
                    new XAttribute("name", "Microsoft-Windows-International-Core"),
                    new XAttribute("processorArchitecture", procArch),
                    new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                    new XAttribute("language", "neutral"),
                    new XAttribute("versionScope", "nonSxS"),
                    new XElement(UnattendNs + "InputLocale", lang.Equals("en-US", StringComparison.OrdinalIgnoreCase) ? "0409:00000409" : lang),
                    new XElement(UnattendNs + "SystemLocale", lang),
                    new XElement(UnattendNs + "UILanguage", lang),
                    new XElement(UnattendNs + "UILanguageFallback", "en-US"),
                    new XElement(UnattendNs + "UserLocale", lang)));
            }

            var shellComp = new XElement(UnattendNs + "component",
                new XAttribute("name", "Microsoft-Windows-Shell-Setup"),
                new XAttribute("processorArchitecture", procArch),
                new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                new XAttribute("language", "neutral"),
                new XAttribute("versionScope", "nonSxS"));

            if (wantsFirstBootLocal)
            {
                const string username = "ProjectZeroSetup";
                const string displayName = "Project Zero Setup";

                var passwordElement = new XElement(UnattendNs + "Password",
                    new XElement(UnattendNs + "Value", string.Empty),
                    new XElement(UnattendNs + "PlainText", "true"));

                var localAccountElement = new XElement(UnattendNs + "LocalAccount",
                    new XAttribute(WcmNs + "action", "add"),
                    passwordElement,
                    new XElement(UnattendNs + "DisplayName", displayName),
                    new XElement(UnattendNs + "Group", "Administrators"),
                    new XElement(UnattendNs + "Name", username));

                shellComp.Add(new XElement(UnattendNs + "UserAccounts",
                    new XElement(UnattendNs + "LocalAccounts", localAccountElement)));

                shellComp.Add(new XElement(UnattendNs + "OOBE",
                    new XElement(UnattendNs + "HideEULAPage", "true"),
                    new XElement(UnattendNs + "HideLocalAccountScreen", "true"),
                    new XElement(UnattendNs + "HideOnlineAccountScreens", "true"),
                    new XElement(UnattendNs + "HideOEMRegistrationScreen", "true"),
                    new XElement(UnattendNs + "HideWirelessSetupInOOBE", "true"),
                    new XElement(UnattendNs + "SkipMachineOOBE", "true"),
                    new XElement(UnattendNs + "SkipUserOOBE", "true"),
                    new XElement(UnattendNs + "ProtectYourPC", "3")));

                shellComp.Add(new XElement(UnattendNs + "AutoLogon",
                    new XElement(UnattendNs + "Enabled", "true"),
                    new XElement(UnattendNs + "LogonCount", "1"),
                    new XElement(UnattendNs + "Username", username),
                    new XElement(UnattendNs + "Password",
                        new XElement(UnattendNs + "Value", string.Empty),
                        new XElement(UnattendNs + "PlainText", "true"))));
            }

            if (emitFirstBoot)
            {
                shellComp.Add(new XElement(UnattendNs + "FirstLogonCommands",
                    new XElement(UnattendNs + "SynchronousCommand",
                        new XAttribute(WcmNs + "action", "add"),
                        new XElement(UnattendNs + "Order", "1"),
                        new XElement(UnattendNs + "CommandLine", @"C:\Windows\Setup\ProjectZero\ProjectZeroSetup.exe"),
                        new XElement(UnattendNs + "Description", "Launch PROJECT ZERO Interactive First-Boot Setup"))));
            }

            oobePass.Add(shellComp);
            unattendRoot.Add(oobePass);
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), unattendRoot);
        return doc.Declaration + Environment.NewLine + doc;
    }

    private static string NormalizeArch(string? arch)
    {
        if (string.IsNullOrWhiteSpace(arch)) return "amd64";
        var a = arch.Trim().ToLowerInvariant();
        if (a is "arm64" or "aarch64") return "arm64";
        if (a is "x86") return "x86";
        return "amd64";
    }

    public static string SanitizeComputerName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "ProjectZero";
        var filtered = new string(raw.Trim().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray());
        if (filtered.Length > 15) filtered = filtered[..15];
        filtered = filtered.Trim('-');
        if (string.IsNullOrWhiteSpace(filtered) || filtered.All(char.IsAsciiDigit)) return "ProjectZero";
        return filtered;
    }
}
