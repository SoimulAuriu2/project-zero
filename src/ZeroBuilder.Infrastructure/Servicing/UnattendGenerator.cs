using System.Xml.Linq;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Generates a standards-compliant Windows Setup autounattend.xml for optional Fast Light ISO
/// specialize customization and/or pre-configured local account OOBE setup without bypassing
/// Windows licensing, TPM, Secure Boot, or Defender.
/// </summary>
public static class UnattendGenerator
{
    private static readonly XNamespace UnattendNs = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace WcmNs = "http://schemas.microsoft.com/WMIConfig/2002/State";

    public static string GenerateAutounattendXml(StyleAndOobeSettings settings) =>
        GenerateAutounattendXml(settings, includeSpecializeSetupScript: false);

    public static string GenerateAutounattendXml(StyleAndOobeSettings? settings, bool includeSpecializeSetupScript)
    {
        var wantsLocalAccount = settings?.AccountMode == AccountSetupMode.PreconfiguredLocalAccount;

        if (!wantsLocalAccount && !includeSpecializeSetupScript)
        {
            throw new InvalidOperationException("autounattend.xml local account generation requested when AccountMode is OnlineMicrosoftAccount.");
        }

        var unattendRoot = new XElement(UnattendNs + "unattend",
            new XAttribute(XNamespace.Xmlns + "wcm", WcmNs.NamespaceName));

        if (includeSpecializeSetupScript)
        {
            var runCmd = new XElement(UnattendNs + "RunSynchronousCommand",
                new XAttribute(WcmNs + "action", "add"),
                new XElement(UnattendNs + "Order", "1"),
                new XElement(UnattendNs + "Path", @"powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Windows\Setup\Scripts\ProjectZero-Specialize.ps1"),
                new XElement(UnattendNs + "Description", "Apply PROJECT ZERO approved customization"));

            var deployComp = new XElement(UnattendNs + "component",
                new XAttribute("name", "Microsoft-Windows-Deployment"),
                new XAttribute("processorArchitecture", "amd64"),
                new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                new XAttribute("language", "neutral"),
                new XAttribute("versionScope", "nonSxS"),
                new XElement(UnattendNs + "RunSynchronous", runCmd));

            unattendRoot.Add(new XElement(UnattendNs + "settings",
                new XAttribute("pass", "specialize"),
                deployComp));
        }

        if (wantsLocalAccount && settings is not null)
        {
            var username = settings.LocalAccountUsername?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(username))
            {
                throw new ArgumentException("Local account username cannot be empty.", nameof(settings));
            }

            var password = settings.LocalAccountPassword ?? string.Empty;
            var passwordElement = new XElement(UnattendNs + "Password",
                new XElement(UnattendNs + "Value", password),
                new XElement(UnattendNs + "PlainText", "true"));

            var localAccountElement = new XElement(UnattendNs + "LocalAccount",
                new XAttribute(WcmNs + "action", "add"),
                passwordElement,
                new XElement(UnattendNs + "DisplayName", username),
                new XElement(UnattendNs + "Group", "Administrators"),
                new XElement(UnattendNs + "Name", username));

            var shellComponent = new XElement(UnattendNs + "component",
                new XAttribute("name", "Microsoft-Windows-Shell-Setup"),
                new XAttribute("processorArchitecture", "amd64"),
                new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                new XAttribute("language", "neutral"),
                new XAttribute("versionScope", "nonSxS"),
                new XElement(UnattendNs + "UserAccounts",
                    new XElement(UnattendNs + "LocalAccounts", localAccountElement)),
                new XElement(UnattendNs + "OOBE",
                    new XElement(UnattendNs + "HideOEMRegistrationScreen", "true"),
                    new XElement(UnattendNs + "HideWirelessSetupInOOBE", "false")));

            unattendRoot.Add(new XElement(UnattendNs + "settings",
                new XAttribute("pass", "oobeSystem"),
                shellComponent));
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), unattendRoot);
        return doc.Declaration + Environment.NewLine + doc;
    }
}
