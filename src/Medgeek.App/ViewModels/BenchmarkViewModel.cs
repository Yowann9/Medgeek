using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core.Benchmark;
using Medgeek.Core.Logging;
using Medgeek.Stress;

namespace Medgeek.App.ViewModels;

/// <summary>Ligne du classement des PC testés.</summary>
public sealed class BenchHistoryRow
{
    public BenchHistoryRow(BenchmarkRun run, int max, bool isCurrent)
    {
        Run = run;
        BarRatio = max > 0 ? Math.Max(0.02, (double)run.TotalScore / max) : 0;
        IsCurrent = isCurrent;
    }

    public BenchmarkRun Run { get; }
    public string Title => string.IsNullOrWhiteSpace(Run.Label) ? Run.Machine : $"{Run.Label} ({Run.Machine})";
    public string Hardware => $"{Run.Cpu} · {Run.Gpu}";
    public string Date => Run.Date.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("fr-FR"));
    public string Score => Run.TotalScore.ToString("N0", CultureInfo.GetCultureInfo("fr-FR"));
    public string Detail => $"graphique {Run.GraphicsScore:N0} · processeur {Run.CpuScore:N0}";
    /// <summary>Longueur de la barre (0 à 1) par rapport au meilleur score.</summary>
    public double BarRatio { get; }
    public GridLength BarWidth => new(BarRatio, GridUnitType.Star);
    public GridLength BarRest => new(1 - BarRatio, GridUnitType.Star);
    public bool IsCurrent { get; }
}

/// <summary>Page Benchmark : score graphique, processeur et global, comparé aux PC déjà testés.</summary>
public sealed partial class BenchmarkViewModel : ObservableObject
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly AppServices _services;
    private readonly ComponentsViewModel _components;
    private readonly BenchmarkHistory _history;
    private BenchmarkRunner? _runner;
    private WriteableBitmap? _bitmap;

    public BenchmarkViewModel(AppServices services, ComponentsViewModel components)
    {
        _services = services;
        _components = components;
        _history = new BenchmarkHistory(Path.Combine(services.Paths.DataDirectory, "benchmarks.json"));
        _services.Sensors.Updated += r => _runner?.OnSensors(r);
        RefreshHistory(null);
    }

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))] private bool _isRunning;
    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _status = "Environ 1 min 30 : deux tests graphiques en 2560 × 1440 puis un test processeur. Fermez les autres programmes.";
    [ObservableProperty] private string _currentTest = "";
    [ObservableProperty] private string _currentFps = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private ImageSource? _preview;

    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private string _totalScore = "";
    [ObservableProperty] private string _graphicsScore = "";
    [ObservableProperty] private string _cpuScore = "";
    [ObservableProperty] private string _tier = "";
    [ObservableProperty] private string _resultNote = "";
    public ObservableCollection<string> ResultLines { get; } = [];
    public ObservableCollection<BenchHistoryRow> History { get; } = [];

    private bool CanStart() => !IsRunning;
    private bool CanStop() => IsRunning;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (MessageBox.Show("Lancer le benchmark (environ 1 min 30) ?\n\nLa carte graphique et le processeur vont tourner à fond ; " +
                            "les températures sont surveillées et le test s'arrête tout seul en cas de surchauffe.",
                "Benchmark", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RunAsync();
    }

    /// <summary>Déroulement complet (aussi utilisé par le test automatique).</summary>
    public async Task<BenchmarkRun?> RunAsync(TimeSpan? testDuration = null, bool save = true)
    {
        if (IsRunning) return null;
        IsRunning = true;
        HasResult = false;
        ResultLines.Clear();
        Status = "Préparation…";
        try
        {
            await _components.EnsureLoadedAsync();
            var sheet = _components.LastSheet;
            var cpu = sheet?.Cpus.FirstOrDefault()?.Name ?? "";
            var gpu = sheet?.Gpus.OrderByDescending(g => g.VramBytes ?? 0).FirstOrDefault()?.Name ?? "";
            var ram = sheet is null ? "" : $"{sheet.TotalMemoryBytes / (1024.0 * 1024 * 1024):0} Go";

            using var runner = new BenchmarkRunner(_services.Settings.Stress) { TestDuration = testDuration ?? TimeSpan.FromSeconds(20) };
            runner.Progress += p => Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                CurrentTest = $"{p.Index}/{p.Count} — {p.Test}";
                CurrentFps = $"{p.CurrentFps:0.0} {(p.Index == 3 ? "étapes/s" : "images/s")}";
                Progress = ((p.Index - 1) + Math.Min(1, p.Seconds / p.Duration)) / p.Count * 100;
            }));
            runner.Preview += bytes => Application.Current?.Dispatcher.BeginInvoke(new Action(() => ShowPreview(bytes)));
            _runner = runner;
            Status = "Benchmark en cours…";

            var run = await runner.RunAsync(cpu, gpu, ram);
            run.Label = Label.Trim();
            _runner = null;
            ShowResult(run);
            if (run.Valid && save) _history.Add(run);
            RefreshHistory(run);
            return run;
        }
        catch (Exception ex)
        {
            AppLog.Error("Benchmark", ex);
            Status = "Erreur : " + ex.Message;
            return null;
        }
        finally
        {
            _runner = null;
            IsRunning = false;
            CurrentTest = "";
            CurrentFps = "";
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _runner?.StopByUser();

    public void Abort() => _runner?.StopByUser();

    private void ShowPreview(byte[] bgra)
    {
        _bitmap ??= new WriteableBitmap(BenchmarkRunner.PreviewWidth, BenchmarkRunner.PreviewHeight, 96, 96, PixelFormats.Bgr32, null);
        _bitmap.WritePixels(new Int32Rect(0, 0, BenchmarkRunner.PreviewWidth, BenchmarkRunner.PreviewHeight), bgra, BenchmarkRunner.PreviewWidth * 4, 0);
        Preview ??= _bitmap;
    }

    private void ShowResult(BenchmarkRun run)
    {
        HasResult = true;
        TotalScore = run.Valid ? run.TotalScore.ToString("N0", Fr) : "—";
        GraphicsScore = run.Valid ? run.GraphicsScore.ToString("N0", Fr) : "—";
        CpuScore = run.Valid ? run.CpuScore.ToString("N0", Fr) : "—";
        Tier = run.Valid ? BenchmarkScoring.Tier(run.TotalScore) : "";
        foreach (var t in run.Tests)
            ResultLines.Add($"{t.Name} : {t.Fps.ToString("0.0", Fr)} {(t.Name.StartsWith("Test processeur") ? "étapes/s" : "images/s")}");
        if (run.CpuTempMax is not null || run.GpuTempMax is not null)
            ResultLines.Add($"Températures maximales : processeur {run.CpuTempMax?.ToString("0", Fr) ?? "—"} °C, carte graphique {run.GpuTempMax?.ToString("0", Fr) ?? "—"} °C");
        ResultLines.Add($"{run.Cpu} · {run.Gpu} · {run.Ram}");
        if (run.Valid)
        {
            var all = _history.Load();
            ResultNote = $"Classement : {BenchmarkScoring.Rank(run, all)}ᵉ sur {all.Count(h => h.Valid && h.Version == run.Version) + 1} PC testés avec Medgeek.";
            Status = "Benchmark terminé.";
        }
        else
        {
            ResultNote = run.Note ?? "";
            Status = "Benchmark interrompu : score non enregistré.";
        }
    }

    private void RefreshHistory(BenchmarkRun? current)
    {
        History.Clear();
        var all = _history.Load().Where(r => r.Valid && r.Version == BenchmarkScoring.Version).ToList();
        if (all.Count == 0) return;
        var max = all.Max(r => r.TotalScore);
        foreach (var r in all.OrderByDescending(r => r.TotalScore).Take(30))
            History.Add(new BenchHistoryRow(r, max, current is not null && r.Date == current.Date && r.Machine == current.Machine));
    }

    [RelayCommand]
    private void OpenHistory()
    {
        try
        {
            Directory.CreateDirectory(_services.Paths.DataDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_services.Paths.DataDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Ouverture du dossier data", ex); }
    }
}
