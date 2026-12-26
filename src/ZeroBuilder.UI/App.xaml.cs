using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ZeroBuilder.Application.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;
using ZeroBuilder.Infrastructure.System;
using ZeroBuilder.UI.ViewModels;

namespace ZeroBuilder.UI;

public partial class App : System.Windows.Application
{
    private StructuredLogger? _logger;

    protected override void OnStartup(StartupEventArgs e)
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);

        var paths = new PortablePathResolver();
        _logger = new StructuredLogger(paths.DefaultLogsDirectory);
        _logger.Info("Startup", $"Zero Builder v{ReportAndConfigExporter.BuilderVersion} started. AppRoot='{paths.AppRoot}', Elevated={HostPreflightInspector.IsProcessElevated()}.");

        DispatcherUnhandledException += (_, args) =>
        {
            _logger?.Error("UnhandledException", args.Exception.ToString());
            MessageBox.Show(
                $"An unexpected error occurred:\n\n{args.Exception.Message}\n\nDetails were saved to the session log.",
                "Zero Builder Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        string? initialIsoPath = ParseStringArg(e.Args, "--iso");
        int? initialViewIndex = ParseIntArg(e.Args, "--view");
        string? capturePath = ParseStringArg(e.Args, "--capture");
        bool seedDemoState = HasFlagArg(e.Args, "--demo-state");

        var catalogLoader = new JsonCatalogLoader();
        var dismRunner = new DismRunner(_logger);
        var isoMounter = new IsoMounter(_logger);
        var registryServicer = new OfflineRegistryServicer(_logger);
        var isoGenerator = new IsoGeneratorService(_logger);
        var preflight = new HostPreflightInspector(dismRunner);
        var orchestrator = new InspectionOrchestrator(preflight, isoMounter, dismRunner, _logger);
        var exporter = new ReportAndConfigExporter(paths, _logger);
        var engine = new OfflineOptimizationEngine(preflight, isoMounter, dismRunner, registryServicer, isoGenerator, paths, _logger);

        var vm = new MainViewModel(paths, _logger, catalogLoader, orchestrator, exporter, engine, dismRunner, initialIsoPath);
        if (!string.IsNullOrWhiteSpace(capturePath) && seedDemoState)
        {
            vm.SeedDemoCaptureState();
        }
        if (initialViewIndex is >= 0 and <= 6)
        {
            vm.SelectedNavIndex = initialViewIndex.Value;
        }
        if (!string.IsNullOrWhiteSpace(capturePath) && initialViewIndex == 3 && !seedDemoState)
        {
            vm.IconPack = ZeroBuilder.Core.Models.SystemIconPackChoice.ProjectZeroMinimal;
            vm.IconTintHex = "#8B5CF6";
        }

        var window = new MainWindow
        {
            DataContext = vm
        };
        if (!string.IsNullOrWhiteSpace(capturePath))
        {
            window.ContentRendered += async (_, _) =>
            {
                await System.Threading.Tasks.Task.Delay(650);
                try
                {
                    var dir = System.IO.Path.GetDirectoryName(capturePath);
                    if (!string.IsNullOrWhiteSpace(dir)) System.IO.Directory.CreateDirectory(dir);
                    var target = (Visual?)window.Content ?? window;
                    var dpi = VisualTreeHelper.GetDpi(window);
                    int pw = Math.Max(1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
                    int ph = Math.Max(1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));
                    var rtb = new global::System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96.0 * dpi.DpiScaleX, 96.0 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                    rtb.Render(target);
                    var enc = new global::System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(global::System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using var fs = System.IO.File.Create(capturePath);
                    enc.Save(fs);
                    _logger?.Info("Capture", $"Saved screenshot to '{capturePath}' ({pw}x{ph}).");
                }
                catch (Exception ex)
                {
                    _logger?.Error("Capture", $"Screenshot capture to '{capturePath}' failed: {ex}");
                }
                finally
                {
                    Shutdown(0);
                }
            };
        }
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.Info("Shutdown", "Zero Builder exiting.");
        _logger?.Dispose();
        base.OnExit(e);
    }

    private static bool HasFlagArg(string[] args, string flag)
    {
        foreach (var arg in args)
        {
            if (arg.Equals(flag, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string? ParseStringArg(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static int? ParseIntArg(string[] args, string flag)
    {
        var raw = ParseStringArg(args, flag);
        return int.TryParse(raw, out var val) ? val : null;
    }
}
