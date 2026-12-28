using System.Diagnostics;
using System.Security.Cryptography;
using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Tests;

public class ShortcutHardLinkSafetyTests
{
    [Fact]
    public void SetShortcutIcon_NeverWritesThroughAHardLink()
    {
        var dir = Directory.CreateTempSubdirectory("pz-lnk-").FullName;
        try
        {
            var store = Path.Combine(dir, "store.lnk");
            var script = Path.Combine(dir, "t.ps1");

            // Step 1: create shortcut + hard link
            var setupScript = Path.Combine(dir, "setup.ps1");
            File.WriteAllText(setupScript, """
                $ErrorActionPreference = 'Stop'
                $wsh = New-Object -ComObject WScript.Shell
                $store = Join-Path $PSScriptRoot 'store.lnk'
                $lnk = Join-Path $PSScriptRoot 'File Explorer.lnk'
                $sc = $wsh.CreateShortcut($store); $sc.TargetPath = "$env:SystemRoot\explorer.exe"; $sc.Save()
                New-Item -ItemType HardLink -Path $lnk -Target $store | Out-Null
                """);
            RunPowerShell(setupScript);

            var before = SHA256.HashData(File.ReadAllBytes(store));

            // Step 2: run Set-PZShortcutIcon against the hard link
            File.WriteAllText(script, SafeShortcutScript.Function + """

                $ErrorActionPreference = 'Stop'
                $wsh = New-Object -ComObject WScript.Shell
                $lnk = Join-Path $PSScriptRoot 'File Explorer.lnk'
                Set-PZShortcutIcon $wsh $lnk "$env:SystemRoot\System32\shell32.dll,3"
                if ($wsh.CreateShortcut($lnk).IconLocation -notlike '*shell32.dll,3') { exit 12 }
                if (@(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '~pz*').Count) { exit 13 }
                """);
            RunPowerShell(script);

            var after = SHA256.HashData(File.ReadAllBytes(store));
            Assert.Equal(before, after);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void RunPowerShell(string scriptPath)
    {
        var psi = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(60000));
        Assert.True(p.ExitCode == 0, $"exit={p.ExitCode}; stdout={stdout}; stderr={stderr}");
    }
}
