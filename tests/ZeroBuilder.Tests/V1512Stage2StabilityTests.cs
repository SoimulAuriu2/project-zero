using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Tests;

public sealed class V1512Stage2StabilityTests
{
    private static string FindRepoRoot()
    {
        var resolver = new PortablePathResolver();
        var dir = new DirectoryInfo(resolver.CatalogDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "ZeroBuilder.Setup", "SetupExecutor.cs")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void SpecializeScript_SuppressesNoisyTaskbarDaUnauthorizedWarning()
    {
        var style = new StyleAndOobeSettings { ApplyCustomStyle = true, HideWidgetsButton = true };
        var script = SetupScriptGenerator.GenerateSpecializeScript(
            Array.Empty<EvaluatedModification>(),
            WallpaperChoice.Wallpaper1,
            null,
            style,
            hasCustomIcons: false);

        Assert.Contains("catch [System.UnauthorizedAccessException]", script, StringComparison.Ordinal);
        Assert.Contains("if ($Name -ne 'TaskbarDa')", script, StringComparison.Ordinal);
    }

    [Fact]
    public void SetupApp_HasSingleInstanceMutex_ShellGuard_AndDomainCrashHandlers()
    {
        var appCs = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "ZeroBuilder.Setup", "App.xaml.cs"));
        Assert.Contains(@"Global\ProjectZero_Stage2Setup", appCs, StringComparison.Ordinal);
        Assert.Contains("--run-updates-worker", appCs, StringComparison.Ordinal);
        Assert.Contains("--shell-guard=", appCs, StringComparison.Ordinal);
        Assert.Contains("LaunchShellGuard(", appCs, StringComparison.Ordinal);
        Assert.Contains("TryClearRebootingMarker()", appCs, StringComparison.Ordinal);
        Assert.Contains("AppDomain.CurrentDomain.UnhandledException", appCs, StringComparison.Ordinal);
        Assert.Contains("TaskScheduler.UnobservedTaskException", appCs, StringComparison.Ordinal);
    }

    [Fact]
    public void SetupExecutor_UsesIsolatedStaSyncWuaWorker_WithNoUnsafeAsyncComCallbacks()
    {
        var execCs = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "ZeroBuilder.Setup", "SetupExecutor.cs"));
        Assert.Contains("RunWindowsAndDriverUpdatesWorker(", execCs, StringComparison.Ordinal);
        Assert.Contains("ApartmentState.STA", execCs, StringComparison.Ordinal);
        Assert.Contains("RebootRequiredBeforeInstallation", execCs, StringComparison.Ordinal);
        Assert.Contains("IsBusy", execCs, StringComparison.Ordinal);
        Assert.Contains("0x80240016", execCs, StringComparison.Ordinal);
        Assert.Contains("RebootingMarkerPath", execCs, StringComparison.Ordinal);
        Assert.Contains("p.ExitCode != 1056", execCs, StringComparison.Ordinal);
        Assert.Contains("try {{ [Microsoft.Win32.Registry]::SetValue($adv, 'TaskbarDa'", execCs, StringComparison.Ordinal);
        Assert.Contains("RunPowerShellFile(sb.ToString(), log, 180000);", execCs, StringComparison.Ordinal);

        Assert.DoesNotContain("WuaCallback", execCs, StringComparison.Ordinal);
        Assert.DoesNotContain("\"BeginDownload\"", execCs, StringComparison.Ordinal);
        Assert.DoesNotContain("\"BeginInstall\"", execCs, StringComparison.Ordinal);
        Assert.DoesNotContain("\"BeginSearch\"", execCs, StringComparison.Ordinal);
        Assert.DoesNotContain("ReleaseComObjectSafe(prog)", execCs, StringComparison.Ordinal);
    }

    [Fact]
    public void AllXamlFiles_DoNotUseCurlyMarkupExtensionsInsidePropertyElements()
    {
        var srcDir = Path.Combine(FindRepoRoot(), "src");
        var rx = new System.Text.RegularExpressions.Regex(@">\{(DynamicResource|StaticResource|Binding|TemplateBinding)");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcDir, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            if (rx.IsMatch(text))
            {
                offenders.Add(Path.GetRelativePath(srcDir, file));
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void WingetProgress_StreamsByteRatios_InSetup()
    {
        var root = FindRepoRoot();
        var setupCs = File.ReadAllText(Path.Combine(root, "src", "ZeroBuilder.Setup", "SetupExecutor.cs"));

        Assert.Contains("TryExtractWingetDownloadProgress", setupCs, StringComparison.Ordinal);
        Assert.Contains("WingetByteRatioRegex", setupCs, StringComparison.Ordinal);
        Assert.Contains("inSilentInstall", setupCs, StringComparison.Ordinal);
        Assert.Contains("ch == '\\r' || ch == '\\n'", setupCs, StringComparison.Ordinal);
    }

    [Fact]
    public void Stage2_ZeroAuraToggle_UsesVerifiedGitHubDownload_AndSkipsWinget()
    {
        var root = FindRepoRoot();
        var setupXaml = File.ReadAllText(Path.Combine(root, "src", "ZeroBuilder.Setup", "MainWindow.xaml"));
        var setupCs = File.ReadAllText(Path.Combine(root, "src", "ZeroBuilder.Setup", "SetupExecutor.cs"));

        Assert.Contains("x:Name=\"ChkInstallZeroAura\"", setupXaml, StringComparison.Ordinal);
        Assert.Contains("ZeroAuraQueueId", setupCs, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", setupCs, StringComparison.Ordinal);
        Assert.Contains("Blocked Zip Slip path", setupCs, StringComparison.Ordinal);
        Assert.Contains("ZeroAura-win-x64.zip", setupCs, StringComparison.Ordinal);
        Assert.Contains("IsTrustedAuraHost", setupCs, StringComparison.Ordinal);
    }
}
