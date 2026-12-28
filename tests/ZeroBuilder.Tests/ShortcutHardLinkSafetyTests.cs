using System.Diagnostics;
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
            var script = Path.Combine(dir, "t.ps1");
            File.WriteAllText(script, SafeShortcutScript.Function + """

                $ErrorActionPreference = 'Stop'
                $wsh = New-Object -ComObject WScript.Shell
                $store = Join-Path $PSScriptRoot 'store.lnk'
                $lnk = Join-Path $PSScriptRoot 'File Explorer.lnk'
                $sc = $wsh.CreateShortcut($store); $sc.TargetPath = "$env:SystemRoot\explorer.exe"; $sc.Save()
                New-Item -ItemType HardLink -Path $lnk -Target $store | Out-Null
                $before = (Get-FileHash -LiteralPath $store).Hash
                Set-PZShortcutIcon $wsh $lnk "$env:SystemRoot\System32\shell32.dll,3"
                if ((Get-FileHash -LiteralPath $store).Hash -ne $before) { exit 1 }
                if ($wsh.CreateShortcut($lnk).IconLocation -notlike '*shell32.dll,3') { exit 2 }
                if (@(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '~pz*').Count) { exit 3 }
                """);
            using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"") { CreateNoWindow = true })!;
            Assert.True(p.WaitForExit(60000));
            Assert.Equal(0, p.ExitCode);
        }
        finally { Directory.Delete(dir, true); }
    }
}
