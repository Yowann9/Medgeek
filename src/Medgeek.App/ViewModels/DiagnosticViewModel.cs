using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Diagnostics;
using Medgeek.Core.Logging;
using Medgeek.Diagnostic;
using Medgeek.Reporting;

namespace Medgeek.App.ViewModels;

/// <summary>Rubrique affichée dans la page Diagnostic.</summary>
public sealed record SectionView(string Glyph, string Title, Severity Worst, bool Completed, IReadOnlyList<Finding> Findings);

public sealed partial class DiagnosticViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly ComponentsViewModel _components;
    private CancellationTokenSource? _cts;

    public DiagnosticViewModel(AppServices services, ComponentsViewModel components)
    {
        _services = services;
        _components = components;
    }

    public DiagnosticReport? Report { get; private set; }
    public ObservableCollection<SectionView> Sections { get; } = [];
    public ObservableCollection<Finding> Problems { get; } = [];

    [ObservableProperty] private string _clientName = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(IntegrityCommand), nameof(PdfCommand))]
    private bool _isBusy;
    [ObservableProperty] private int _progress;
    [ObservableProperty] private string _step = "";
    [ObservableProperty] private bool _hasReport;
    [ObservableProperty] private int _score;
    [ObservableProperty] private Severity _scoreLevel = Severity.Unknown;
    [ObservableProperty] private string _verdict = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _lastPdf = "";

    private bool CanRun() => !IsBusy;

    /// <summary>Diagnostic complet en lecture seule (aucune modification du PC).</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        IsBusy = true;
        Message = "";
        _cts = new CancellationTokenSource();
        try
        {
            Step = "Analyse du matériel";
            await _components.EnsureLoadedAsync();
            var sheet = _components.LastSheet ?? await Task.Run(() => _services.Inventory.Collect());
            var progress = new Progress<DiagnosticProgress>(p => { Progress = p.Percent; Step = p.Step; });
            var report = await new DiagnosticService().RunAsync(sheet, _services.Sensors.Latest, progress, _cts.Token);
            report.ClientName = ClientName.Trim();
            Show(report);
        }
        catch (OperationCanceledException)
        {
            Message = "Diagnostic annulé.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Diagnostic", ex);
            Message = "Erreur pendant le diagnostic : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            Step = "";
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>
    /// SFC + DISM : ces outils RÉPARENT Windows. Confirmation obligatoire et point de restauration avant.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task IntegrityAsync()
    {
        var ok = MessageBox.Show(
            "Vérifier et réparer les fichiers de Windows (DISM puis SFC) ?\n\n" +
            "• Durée : 10 à 30 minutes, connexion internet conseillée.\n" +
            "• Les fichiers endommagés seront réparés automatiquement.\n" +
            "• Un point de restauration sera créé avant.",
            "Intégrité de Windows", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            Step = "Création d'un point de restauration";
            var error = await Task.Run(() => RestorePoint.Create("Medgeek - avant réparation de Windows"));
            if (error is not null)
            {
                var go = MessageBox.Show(
                    $"Le point de restauration n'a pas pu être créé :\n{error}\n\nContinuer quand même ?",
                    "Intégrité de Windows", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (go != MessageBoxResult.Yes) return;
            }

            var progress = new Progress<DiagnosticProgress>(p => { Progress = p.Percent; Step = p.Step; });
            var section = await new IntegrityChecker().RunAsync(progress, _cts.Token);

            var report = Report ?? new DiagnosticReport { ClientName = ClientName.Trim() };
            report.Sections.RemoveAll(s => s.Id == section.Id);
            report.Sections.Add(section);
            Show(report);
        }
        catch (OperationCanceledException)
        {
            Message = "Vérification annulée.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Intégrité de Windows", ex);
            Message = "Erreur : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            Step = "";
        }
    }

    private bool CanPdf() => !IsBusy && Report is not null;

    [RelayCommand(CanExecute = nameof(CanPdf))]
    private async Task PdfAsync()
    {
        if (Report is null) return;
        try
        {
            Report.ClientName = ClientName.Trim();
            var folder = ClientFolder();
            var pdf = Path.Combine(folder, "Diagnostic.pdf");
            await SaveAsync(Report, folder, pdf);
            LastPdf = pdf;
            Message = $"Rapport enregistré : {pdf}";
            Process.Start(new ProcessStartInfo(pdf) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Rapport PDF", ex);
            Message = "Rapport impossible : " + ex.Message;
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            var dir = string.IsNullOrEmpty(LastPdf) ? _services.Paths.ClientsDirectory : Path.GetDirectoryName(LastPdf)!;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Message = ex.Message; }
    }

    /// <summary>Enregistre le PDF et la version JSON du diagnostic.</summary>
    public async Task SaveAsync(DiagnosticReport report, string folder, string pdfPath)
    {
        Directory.CreateDirectory(folder);
        var company = _services.Settings.Company;
        var logo = string.IsNullOrWhiteSpace(company.LogoPath) ? null : Path.Combine(_services.Paths.BaseDirectory, company.LogoPath);
        await Task.Run(() => DiagnosticPdf.Generate(report, company, logo, pdfPath));
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(folder, "diagnostic.json"), json, Encoding.UTF8);
        AppLog.Info($"Rapport de diagnostic enregistré : {pdfPath}");
    }

    /// <summary>Dossier d'intervention sur la clé : Clients\Nom_AAAA-MM-JJ.</summary>
    private string ClientFolder()
    {
        var name = string.IsNullOrWhiteSpace(ClientName) ? "Client" : ClientName.Trim();
        var safe = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        return Path.Combine(_services.Paths.ClientsDirectory, $"{safe}_{DateTime.Now:yyyy-MM-dd}");
    }

    private void Show(DiagnosticReport report)
    {
        Report = report;
        Sections.Clear();
        foreach (var s in report.Sections)
            Sections.Add(new SectionView(s.Glyph, s.Title, s.Worst, s.Completed,
                s.Findings.OrderByDescending(f => f.Severity).ToList()));
        Problems.Clear();
        foreach (var p in report.Problems) Problems.Add(p);
        Score = report.Score;
        ScoreLevel = HealthScore.Level(Score);
        Verdict = HealthScore.Verdict(Score);
        HasReport = true;
        PdfCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Utilisé par le test automatique : diagnostic + PDF dans le dossier donné.</summary>
    public async Task<DiagnosticReport?> RunForAutoTestAsync(string folder)
    {
        ClientName = "Test automatique";
        await RunAsync();
        if (Report is null) return null;
        await SaveAsync(Report, folder, Path.Combine(folder, "rapport-diagnostic.pdf"));
        return Report;
    }
}
