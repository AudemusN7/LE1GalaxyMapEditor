using System.IO;
using System.Windows;
using System.Windows.Threading;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor;

public partial class App : Application
{
    private readonly StartupPerformanceTrace _startupTrace = new();

    private readonly bool _launchEditor = true;

    // Headless WPF tests and benchmarks pump the dispatcher as well. They need
    // application resources, but must never load the user's remembered modules.
    public App(bool launchEditor) : this() => _launchEditor = launchEditor;

    public App()
    {
        var executable = Environment.ProcessPath;
        _startupTrace.Mark("App constructor entered", File.Exists(executable)
            ? $"Executable: {new FileInfo(executable).Length:N0} bytes" : null);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!_launchEditor) return;
        _startupTrace.Mark("App.OnStartup entered");

        try
        {
            LegendaryExplorerCoreService.Initialize(TaskScheduler.FromCurrentSynchronizationContext());
            var viewModel = LoadViewModel(e.Args);

            MainWindow editor;
            using (_startupTrace.Measure("Construct MainWindow and apply DataContext"))
            {
                editor = new MainWindow { DataContext = viewModel };
            }

            editor.ContentRendered += (_, _) => _startupTrace.Mark("MainWindow first rendered");
            MainWindow = editor;

            using (_startupTrace.Measure("Show MainWindow"))
            {
                editor.Show();
            }

            await Dispatcher.InvokeAsync(
                () => _startupTrace.Mark("MainWindow dispatcher idle; editor usable"),
                DispatcherPriority.ContextIdle);
            viewModel.WarmPlanetPreviewTextures();

            // Persist timings away from the measured startup path.
            _ = _startupTrace.SaveAsync();
        }
        catch (Exception exception)
        {
            _startupTrace.Mark("Startup failed", exception.GetType().Name);
            var logPath = await _startupTrace.SaveAsync(exception);
            var traceDetail = string.IsNullOrWhiteSpace(logPath)
                ? string.Empty
                : $"\n\nStartup diagnostics: {logPath}";
            MessageBox.Show(
                $"LE1 Galaxy Map Editor could not start.\n\n{exception.Message}{traceDetail}",
                "Startup failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private MainViewModel LoadViewModel(IReadOnlyList<string> arguments)
    {
        var textures = new GalaxyMapTextureService((cacheKey, duration) =>
            _startupTrace.RecordDuration("Decode background texture", duration, cacheKey));
        MainViewModel viewModel;
        using (_startupTrace.Measure("Construct MainViewModel"))
        {
            var baseGameSettings = new BaseGameSettingsStore();
            viewModel = new MainViewModel(
                new CsvGalaxyMapLoader(),
                textures,
                baseGameTlkLocale: baseGameSettings.LoadLocale(),
                saveBaseGameLocale: baseGameSettings.SaveLocale);
        }

        using (_startupTrace.Measure("Load BASEGAME and remembered modules"))
        {
            viewModel.LoadRememberedWorkspace();
        }

        if (arguments.Count > 0 && Directory.Exists(arguments[0]))
        {
            using (_startupTrace.Measure("Load command-line folder", arguments[0]))
            {
                viewModel.LoadFolder(arguments[0]);
            }
        }

        return viewModel;
    }
}
