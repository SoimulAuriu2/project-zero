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
        if (initialViewIndex is >= 0 and <= 6)
        {
            vm.SelectedNavIndex = initialViewIndex.Value;
        }

        var window = new MainWindow
        {
            DataContext = vm
        };
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.Info("Shutdown", "Zero Builder exiting.");
        _logger?.Dispose();
        base.OnExit(e);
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
