using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using Medgeek.App.Services;
using Medgeek.App.ViewModels;
using Medgeek.Core;
using Medgeek.Core.Logging;
using Medgeek.Core.Settings;

namespace Medgeek.App;

public partial class App : Application
{
    private AppServices? _services;
    private static Mutex? _instanceMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Mode « rapport d'exemple » (utilisé par la compilation automatique pour vérifier le PDF)
        var sampleIdx = Array.FindIndex(e.Args, a => a.Equals("--sample-report", StringComparison.OrdinalIgnoreCase));
        if (sampleIdx >= 0)
        {
            var output = sampleIdx + 1 < e.Args.Length ? e.Args[sampleIdx + 1] : "rapport-exemple.pdf";
            try { SampleReport.Write(output); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText(output + ".erreur.txt", ex.ToString()); Shutdown(1); }
            return;
        }

        // Une seule instance : deux Medgeek se disputeraient le pilote de capteurs et les sauvegardes
        _instanceMutex = new Mutex(true, @"Global\Medgeek-instance-unique", out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("Medgeek est déjà ouvert sur ce PC.", "Medgeek", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        // Affichage des nombres et dates à la française, quel que soit le Windows du client
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.DefaultThreadCurrentCulture = fr;
        CultureInfo.DefaultThreadCurrentUICulture = fr;
        Thread.CurrentThread.CurrentCulture = fr;
        Thread.CurrentThread.CurrentUICulture = fr;

        var paths = AppPaths.Default();
        AppLog.Initialize(Path.Combine(paths.LogsDirectory, $"medgeek-{DateTime.Now:yyyy-MM-dd}.log"));
        AppLog.Info($"Démarrage de Medgeek sur {Environment.MachineName} ({Environment.OSVersion})");

        // Filets de sécurité : une erreur ne doit jamais fermer l'appli sans prévenir
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("Tâche en erreur non observée", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppLog.Error("Erreur fatale", args.ExceptionObject as Exception);
            _services?.Dispose(); // retirer le pilote même en cas de crash
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _services?.Dispose();

        if (!IsAdministrator())
        {
            MessageBox.Show("Medgeek doit être lancé en tant qu'administrateur.\nCertaines fonctions seront indisponibles.",
                "Medgeek", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        var settings = SettingsStore.Load(paths.SettingsFile);
        _services = new AppServices(paths, settings);

        var main = new MainViewModel(_services);
        var window = new MainWindow { DataContext = main };
        MainWindow = window;
        window.Show();

        // Chargement du pilote puis démarrage des capteurs, sans bloquer l'interface
        try
        {
            if (settings.AutoLoadSensorDriver)
                await Task.Run(() => _services.Driver.EnsureLoaded());
            main.RefreshDriverState();
            _services.Sensors.Start(settings.SensorRefreshMs);

            var runner = new AutoTestRunner(_services, main, window);
            main.RunAutoTest = () => runner.RunAsync(exitWhenDone: false);
            if (e.Args.Any(a => a.Equals("--autotest", StringComparison.OrdinalIgnoreCase)))
                await runner.RunAsync(exitWhenDone: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Initialisation des capteurs", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLog.Info("Fermeture de Medgeek : remise en état du PC.");
        // Un stress test en cours est arrêté avant tout le reste
        try { (MainWindow?.DataContext as MainViewModel)?.Stress.Abort(); (MainWindow?.DataContext as MainViewModel)?.Benchmark.Abort(); } catch { /* fermeture quand même */ }
        _services?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Fermeture de session Windows : on nettoie aussi.</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _services?.Dispose();
        base.OnSessionEnding(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Erreur dans l'interface", e.Exception);
        MessageBox.Show($"Une erreur est survenue, l'application continue :\n\n{e.Exception.Message}",
            "Medgeek", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
