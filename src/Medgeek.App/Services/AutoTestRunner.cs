using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Medgeek.App.ViewModels;
using Medgeek.Core.Formatting;
using Medgeek.Core.Hardware;
using Medgeek.Core.Logging;
using Medgeek.Hardware.Driver;

namespace Medgeek.App.Services;

/// <summary>
/// Test automatique : parcourt toutes les pages, capture chaque écran en PNG (rendu interne,
/// sans outil externe) et exporte fiche, capteurs, état du pilote et journal dans « autotest\ »
/// à côté de l'exe. Lancé par « Medgeek.exe --autotest » ou depuis les Paramètres.
/// </summary>
public sealed class AutoTestRunner
{
    private readonly AppServices _services;
    private readonly MainViewModel _main;
    private readonly Window _window;
    private readonly StringBuilder _summary = new();

    public AutoTestRunner(AppServices services, MainViewModel main, Window window)
    {
        _services = services;
        _main = main;
        _window = window;
    }

    public string OutputDirectory => Path.Combine(_services.Paths.BaseDirectory, "autotest");

    /// <param name="exitWhenDone">Ferme Medgeek à la fin et vérifie que le pilote a été retiré.</param>
    public async Task RunAsync(bool exitWhenDone)
    {
        var started = DateTime.Now;
        try
        {
            if (Directory.Exists(OutputDirectory)) Directory.Delete(OutputDirectory, recursive: true);
            Directory.CreateDirectory(OutputDirectory);
        }
        catch (Exception ex)
        {
            AppLog.Error("Test auto : dossier de sortie inaccessible", ex);
            return;
        }

        Line($"Medgeek — test automatique du {started:dd/MM/yyyy HH:mm:ss}");
        Line($"PC : {Environment.MachineName} — {Environment.OSVersion} — 64 bits : {Environment.Is64BitOperatingSystem}");
        Line($"Version Medgeek : {_main.Version}");
        Line($"Dossier de l'exe : {_services.Paths.BaseDirectory}");
        Line($"Pilote de capteurs : {_services.Driver.State} — {_services.Driver.StatusMessage}");
        Line($"Installeur pilote présent sur la clé : {File.Exists(_services.Driver.SetupPath)}");
        Line("");

        // Agrandit la fenêtre pour que les captures montrent les pages entières
        var (oldW, oldH, oldState) = (_window.Width, _window.Height, _window.WindowState);
        _window.WindowState = WindowState.Normal;
        _window.Width = 1600;
        _window.Height = 2400;

        try
        {
            // Laisse le temps aux capteurs de produire plusieurs relevés (courbes, min/max)
            await WaitUntil(() => _main.Hub.HasData, TimeSpan.FromSeconds(20));
            await Task.Delay(6000);

            // Diagnostic complet (lecture seule) + rapport PDF
            try
            {
                var diag = await _main.Diagnostic.RunForAutoTestAsync(OutputDirectory);
                if (diag is null)
                {
                    Line("Diagnostic : AUCUN résultat. " + _main.Diagnostic.Message);
                }
                else
                {
                    Line($"Diagnostic : score {diag.Score}/100, {diag.Problems.Count} problème(s), durée {(diag.FinishedAt - diag.StartedAt).TotalSeconds:0} s");
                    var sb = new StringBuilder();
                    foreach (var s in diag.Sections)
                    {
                        sb.AppendLine($"== {s.Title} [{s.Worst}]{(s.Completed ? "" : " (NON VÉRIFIÉ)")}");
                        foreach (var f in s.Findings)
                            sb.AppendLine($"  [{f.Severity}] {f.Title} | {f.Detail} | {f.Suggestion}");
                    }
                    File.WriteAllText(Path.Combine(OutputDirectory, "diagnostic.txt"), sb.ToString(), Encoding.UTF8);
                    Line($"Rapport PDF : {File.Exists(Path.Combine(OutputDirectory, "rapport-diagnostic.pdf"))}");

                    // Rapport d'intervention d'exemple (mode bilan) à partir de ce diagnostic : vérifie la mise en page.
                    var rec = new Medgeek.Core.Intervention.InterventionRecord
                    {
                        Mode = Medgeek.Core.Intervention.InterventionMode.AnalyseSeule,
                        ClientName = "Test automatique", Problem = "Vérification du rapport", MachineTitle = diag.MachineTitle,
                        Windows = diag.WindowsVersion, HardwareSummary = diag.HardwareSummary, ScoreBefore = diag.Score,
                        ProblemsBefore = Medgeek.Core.Intervention.InterventionRecord.Summarize(diag),
                        Proposals = [new("Exemple de proposition", "Ligne générée par le test automatique.", Medgeek.Core.Severity.Info)],
                    };
                    var pdf = Path.Combine(OutputDirectory, "rapport-intervention-exemple.pdf");
                    var company = _services.Settings.Company;
                    await Task.Run(() => Medgeek.Reporting.InterventionPdf.Generate(rec, company, null, pdf));
                    Line($"Rapport d'intervention (exemple) : {File.Exists(pdf)}");
                }
            }
            catch (Exception ex)
            {
                Line($"Diagnostic ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : diagnostic", ex);
            }

            // Nettoyage et logiciels : ANALYSE SEULE (rien n'est supprimé, désactivé ni installé)
            try
            {
                var sb = new StringBuilder();
                await _main.Cleanup.Files.AnalyzeAsync();
                sb.AppendLine("== Fichiers inutiles (analyse seule)");
                foreach (var c in _main.Cleanup.Files.Categories)
                    sb.AppendLine($"  [{(c.IsSelected ? "x" : " ")}] {c.Name} : {c.SizeText} ({c.RiskText}){(c.Warning is null ? "" : " — " + c.Warning)}");
                sb.AppendLine("  " + _main.Cleanup.Files.Status);

                _main.Cleanup.Startup.RefreshCommand.Execute(null);
                sb.AppendLine($"== Démarrage : {_main.Cleanup.Startup.Status}");
                foreach (var e in _main.Cleanup.Startup.Entries)
                    sb.AppendLine($"  [{(e.IsEnabled ? "actif" : "désactivé")}] {e.Name} — {e.Location} — {e.Command}");

                await _main.Cleanup.Programs.RefreshAsync();
                sb.AppendLine($"== Programmes : {_main.Cleanup.Programs.Status}");
                foreach (var p in _main.Cleanup.Programs.All.Take(400))
                    sb.AppendLine($"  {p.Name} | {p.Publisher} | {p.Version} | MSI={p.IsMsi} | {p.UninstallString}");

                await _main.Cleanup.Registry.ScanAsync();
                sb.AppendLine($"== Registre : {_main.Cleanup.Registry.Status}");
                foreach (var r in _main.Cleanup.Registry.Issues)
                    sb.AppendLine($"  {r.Issue.Category} | {r.Issue.Description} | {r.Issue.KeyPath} | {r.Issue.ValueName} | {r.Issue.Reason}");

                await _main.Software.EnsureLoadedAsync();
                sb.AppendLine($"== Logiciels : {_main.Software.Summary()}");

                File.WriteAllText(Path.Combine(OutputDirectory, "maintenance.txt"), sb.ToString(), Encoding.UTF8);
                Line($"Nettoyage (analyse) : {_main.Cleanup.Files.Status}");
                Line($"Démarrage : {_main.Cleanup.Startup.Entries.Count} entrée(s) ; programmes : {_main.Cleanup.Programs.All.Count} ; registre : {_main.Cleanup.Registry.Issues.Count} entrée(s) orpheline(s)");
                Line($"Logiciels : {_main.Software.Summary()}");
            }
            catch (Exception ex)
            {
                Line($"Nettoyage / logiciels ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : nettoyage / logiciels", ex);
            }

            // Détails du PC (SMART, CPUID, réseau, licence, sécurité) + test de connexion
            try
            {
                await _main.Details.EnsureLoadedAsync();
                await _main.Details.TestConnectionCommand.ExecuteAsync(null);
                var text = _main.Details.Report() + "== Test de connexion : " + _main.Details.ConnectionStatus + Environment.NewLine
                           + string.Join(Environment.NewLine, _main.Details.ConnectionSteps.Select(st => $"  {st.Name} [{st.Severity}] : {st.Result}"));
                File.WriteAllText(Path.Combine(OutputDirectory, "details.txt"), text, Encoding.UTF8);
                Line($"Détails : {_main.Details.Disks.Count} disque(s) — {string.Join(" ; ", _main.Details.Disks.Select(d => d.Model + " : " + d.Verdict))}");
                Line($"Connexion : {_main.Details.ConnectionStatus}");
            }
            catch (Exception ex)
            {
                Line($"Détails ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : détails", ex);
            }

            // Debloat : ANALYSE SEULE (aucun réglage appliqué)
            try
            {
                await _main.Debloat.EnsureScannedAsync();
                var sb = new StringBuilder();
                sb.AppendLine($"== Debloat (analyse seule) : {_main.Debloat.Status}");
                foreach (var g in _main.Debloat.Groups)
                {
                    sb.AppendLine($"-- {g.Title}");
                    foreach (var r in g.Rows)
                        sb.AppendLine($"  [{(r.IsSelected ? "x" : " ")}] {r.Title} : {r.StateText}{(r.Detail.Length > 0 ? " — " + r.Detail : "")}");
                }
                sb.AppendLine($"== Séances d'annulation : {_main.Debloat.Sessions.Count}");
                foreach (var se in _main.Debloat.Sessions) sb.AppendLine($"  {se.Title} — {se.Counts}");
                _main.Debloat.RefreshPower();
                sb.AppendLine("== Alimentation");
                foreach (var pl in _main.Debloat.PowerPlansList) sb.AppendLine($"  {(pl.Active ? "*" : " ")} {pl.Name} ({pl.Plan.Id})");
                sb.AppendLine("  " + _main.Debloat.HibernateText);
                sb.AppendLine("== Profils");
                foreach (var pr in _main.Debloat.Profiles) sb.AppendLine($"  {pr.Name} : {pr.Count}");
                File.WriteAllText(Path.Combine(OutputDirectory, "debloat.txt"), sb.ToString(), Encoding.UTF8);
                Line($"Debloat (analyse) : {_main.Debloat.Status}");
            }
            catch (Exception ex)
            {
                Line($"Debloat ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : debloat", ex);
            }

            // Anti-adware : ANALYSE SEULE (rien n'est mis en quarantaine)
            try
            {
                await _main.Adware.EnsureScannedAsync();
                var sb = new StringBuilder();
                sb.AppendLine($"== Anti-adware (analyse seule) : {_main.Adware.Status}");
                sb.AppendLine($"== Defender : {_main.Adware.DefenderText}");
                foreach (var d in _main.Adware.Detections)
                    sb.AppendLine($"  [{(d.IsSelected ? "x" : " ")}] {d.SeverityText} | {d.Name} | {d.Location} | {d.Source} | {d.ActionText}\n        {d.Detail}");
                sb.AppendLine($"== Séances de quarantaine : {_main.Adware.Sessions.Count}");
                File.WriteAllText(Path.Combine(OutputDirectory, "anti-adware.txt"), sb.ToString(), Encoding.UTF8);
                Line($"Anti-adware (analyse) : {_main.Adware.Status}");
                Line($"Defender : {_main.Adware.DefenderText}");
            }
            catch (Exception ex)
            {
                Line($"Anti-adware ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : anti-adware", ex);
            }

            // Désinstallation : INVENTAIRE SEUL (rien n'est désinstallé) + recherche des restes à blanc
            try
            {
                await _main.Uninstaller.EnsureLoadedAsync();
                var sb = new StringBuilder();
                sb.AppendLine($"== Désinstallation (inventaire seul) : {_main.Uninstaller.Status}");
                var programs = Medgeek.Uninstaller.AppInventory.ListPrograms();
                foreach (var p in programs)
                    sb.AppendLine($"  {p.Name} | {p.Publisher} | {p.Version} | {Medgeek.Core.Uninstall.UninstallRules.Label(p.Kind)} | {p.InstallLocation}");
                // Restes « à blanc » des 5 premiers programmes : ce qui serait proposé APRÈS leur désinstallation
                foreach (var p in programs.Take(5))
                {
                    var others = programs.Where(o => o != p).ToList();
                    var found = Medgeek.Uninstaller.LeftoverScanner.Scan(p, others, CancellationToken.None);
                    sb.AppendLine($"== Restes à blanc pour {p.Name} : {found.Count}");
                    foreach (var l in found) sb.AppendLine($"    {l.Confidence} | {l.Detection.Category} | {l.Detection.Location} | {l.Detection.Detail}");
                }
                File.WriteAllText(Path.Combine(OutputDirectory, "desinstallation.txt"), sb.ToString(), Encoding.UTF8);
                Line($"Désinstallation (inventaire) : {_main.Uninstaller.Status}");
            }
            catch (Exception ex)
            {
                Line($"Désinstallation ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : désinstallation", ex);
            }

            // Utilitaires : lecture seule (raccourcis cassés, menu contextuel, extensions)
            try
            {
                Line($"Utilitaires : {await _main.Utilities.SelfTestAsync()}");
            }
            catch (Exception ex)
            {
                Line($"Utilitaires ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : utilitaires", ex);
            }

            // Stress : mini-test de 25 s (processeur grand jeu de données + 10 % de la RAM libre + GPU + VRAM, charge variable),
            // pour vérifier le moteur et l'arrêt automatique. Sans danger : surveillé comme un vrai test.
            try
            {
                var r = await _main.Stress.RunAsync(
                    Medgeek.Core.Stress.StressTargets.Cpu | Medgeek.Core.Stress.StressTargets.Ram | Medgeek.Core.Stress.StressTargets.Gpu | Medgeek.Core.Stress.StressTargets.Vram,
                    TimeSpan.FromSeconds(25), Medgeek.Core.Stress.CpuMode.Vectoriel, ramPercent: 10,
                    data: Medgeek.Core.Stress.CpuDataSize.Grand, pattern: Medgeek.Core.Stress.LoadPattern.Variable, stopOnError: true);
                Line($"Stress (25 s) : {_main.Stress.Verdict}");
                foreach (var l in _main.Stress.ResultLines) Line("   " + l);
                if (r is null) Line("Stress : non lancé (déjà en cours ?)");
            }
            catch (Exception ex)
            {
                Line($"Stress ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : stress", ex);
            }

            // Benchmark raccourci (5 s par test, non enregistré dans le classement) : vérifie les scènes 3D
            try
            {
                var b = await _main.Benchmark.RunAsync(TimeSpan.FromSeconds(5), save: false);
                if (b is not null)
                {
                    Line($"Benchmark (5 s/test) : global {b.TotalScore}, graphique {b.GraphicsScore}, processeur {b.CpuScore}, valable {b.Valid} {b.Note}");
                    foreach (var t in b.Tests) Line($"   {t.Name} : {t.Fps:0.0} ({t.Frames} en {t.Seconds:0.0} s)");
                }
            }
            catch (Exception ex)
            {
                Line($"Benchmark ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : benchmark", ex);
            }

            // Compatibilité, nettoyage 1 clic (analyse seule), pilotes (recherche Windows Update, sans installer)
            try
            {
                foreach (var c in CompatibilityCheck.Run()) Line($"Compatibilité : {c.Name} = {(c.Ok ? "OK" : "ABSENT")}");
                await _main.Cleanup.Express.AnalyzeAsync();
                Line($"Nettoyage 1 clic (analyse) : {_main.Cleanup.Express.Headline} — registre {_main.Cleanup.Express.Reg.Value}, démarrage {_main.Cleanup.Express.Boot.Value}");
                await _main.Drivers.EnsureLoadedAsync();
                var search = _main.Drivers.SearchCommand.ExecuteAsync(null);
                await Task.WhenAny(search, Task.Delay(TimeSpan.FromMinutes(4)));
                Line($"Pilotes : {_main.Drivers.Status} | {_main.Drivers.Updates.Count} mise(s) à jour : {string.Join(" ; ", _main.Drivers.Updates.Take(5).Select(u => u.Title))}");
                Line($"Pilotes : sites officiels = {string.Join(", ", _main.Drivers.Sources.Select(x => x.Name))} ; {_main.Drivers.Installed.Count} pilote(s) installé(s) listé(s)");
                Line($"Résoudre : {string.Join(" ; ", _main.Diagnostic.Problems.Select(p => $"{p.Id} → {FixService.For(p.Id)?.Label ?? "(aucun)"}"))}");
                foreach (var d in _main.Details.Disks) Line($"Santé disque : {d.Model} = {d.HealthState} {d.HealthPercent} — {d.Lifetime} — {d.Explanation}");
            }
            catch (Exception ex)
            {
                Line($"Nouveautés ÉCHEC : {ex.Message}");
                AppLog.Error("Test auto : nouveautés", ex);
            }

            int index = 1;
            foreach (var item in _main.Items)
            {
                try
                {
                    _main.SelectedItem = item;
                    // Laisse WPF construire et dessiner la nouvelle page avant la capture
                    await _window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    if (item.Page is ComponentsViewModel or HomeViewModel)
                        await WaitUntil(() => !_main.Components.IsBusy && _main.Components.Sections.Count > 0, TimeSpan.FromSeconds(60));
                    await Task.Delay(1500);
                    var file = Path.Combine(OutputDirectory, $"{index:00}-{Sanitize(item.Title)}.png");
                    Capture(file);
                    Line($"Capture OK : {Path.GetFileName(file)}");
                }
                catch (Exception ex)
                {
                    Line($"Capture ÉCHEC pour « {item.Title} » : {ex.Message}");
                    AppLog.Error($"Test auto : page {item.Title}", ex);
                }
                index++;
            }

            // Onglets secondaires des nouvelles pages
            async Task Tab(string pageTitle, Action select, string name)
            {
                try
                {
                    _main.SelectedItem = _main.Items.First(i => i.Title == pageTitle);
                    select();
                    await _window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    await Task.Delay(1200);
                    var file = Path.Combine(OutputDirectory, $"{index:00}-{Sanitize(pageTitle)}-{Sanitize(name)}.png");
                    Capture(file);
                    Line($"Capture OK : {Path.GetFileName(file)}");
                }
                catch (Exception ex)
                {
                    Line($"Capture ÉCHEC pour « {pageTitle} / {name} » : {ex.Message}");
                    AppLog.Error($"Test auto : onglet {pageTitle}/{name}", ex);
                }
                index++;
            }
            await Tab("Debloat", () => _main.Debloat.SelectedTab = "Profils", "Profils");
            await Tab("Debloat", () => _main.Debloat.SelectedTab = "Alimentation", "Alimentation");
            await Tab("Anti-adware", () => _main.Adware.SelectedTab = "Réparations", "Réparations");
            foreach (var t in new[] { "Processeur", "Disques", "Réseau", "Windows" })
                await Tab("Composants", () => _main.Details.SelectedTab = t, t);
            _main.Debloat.SelectedTab = "Réglages";
            _main.Adware.SelectedTab = "Détections";
            _main.Details.SelectedTab = "Résumé";

            ExportTextFiles();
        }
        catch (Exception ex)
        {
            Line($"ERREUR pendant le test : {ex}");
            AppLog.Error("Test auto", ex);
        }
        finally
        {
            _window.Width = oldW;
            _window.Height = oldH;
            _window.WindowState = oldState;
            _main.SelectedItem = _main.Items[0];
        }

        Line("");
        Line($"Durée du test : {(DateTime.Now - started).TotalSeconds:0} s");

        if (exitWhenDone)
        {
            // Remise en état du PC puis vérification que le pilote temporaire a disparu
            _services.Dispose();
            var stillThere = PawnIoDriverManager.TemporaryServiceExists();
            var driverFile = Path.Combine(_services.Paths.DriverWorkDirectory, PawnIoDriverManager.DriverFileName);
            Line($"Après fermeture — service temporaire encore présent : {stillThere} ; fichier pilote encore présent : {File.Exists(driverFile)} ");
            Line("Après fermeture — désinstallation de PawnIO programmée dès la sortie de Medgeek (vérifiée au prochain lancement, voir le journal : « Au démarrage : PawnIO actif = … »).");
        }

        Line("FIN DU TEST");
        WriteSummaryAndLog();

        if (exitWhenDone)
            Application.Current.Shutdown();
    }

    private void ExportTextFiles()
    {
        // Fiche texte (comme le bouton "Copier la fiche")
        var sheet = _main.Components.LastSheet;
        if (sheet is not null)
        {
            File.WriteAllText(Path.Combine(OutputDirectory, "fiche.txt"), SpecSheetFormatter.Format(sheet), Encoding.UTF8);
            File.WriteAllText(Path.Combine(OutputDirectory, "inventaire-erreurs.txt"),
                sheet.CollectionErrors.Count == 0 ? "Aucune erreur." : string.Join(Environment.NewLine, sheet.CollectionErrors), Encoding.UTF8);
            Line($"Inventaire : {sheet.Cpus.Count} CPU, {sheet.Memory.Count} barrette(s), {sheet.Gpus.Count} GPU, {sheet.Disks.Count} disque(s), " +
                 $"{sheet.Monitors.Count} écran(s), {sheet.Batteries.Count} batterie(s) — {sheet.CollectionErrors.Count} erreur(s)");
        }
        else
        {
            Line("Inventaire : AUCUNE fiche produite.");
        }

        // Tous les capteurs, au format CSV (point-virgule, lisible dans Excel)
        var readings = _services.Sensors.Latest;
        var csv = new StringBuilder("Composant;Catégorie;Capteur;Type;Valeur;Min;Max;Voyant\n");
        foreach (var r in readings)
        {
            csv.Append(Esc(r.HardwareName)).Append(';').Append(r.Category).Append(';')
               .Append(Esc(r.Name)).Append(';').Append(r.Kind).Append(';')
               .Append(Num(r.Value)).Append(';').Append(Num(r.Min)).Append(';').Append(Num(r.Max)).Append(';')
               .Append(_services.Evaluator.Evaluate(r)).Append('\n');
        }
        File.WriteAllText(Path.Combine(OutputDirectory, "capteurs.csv"), csv.ToString(), new UTF8Encoding(true));

        var byKind = readings.GroupBy(r => r.Kind).Select(g => $"{Units.KindLabel(g.Key)} : {g.Count()}");
        Line($"Capteurs : {readings.Count} au total ({string.Join(", ", byKind)})");
        Line($"Composants vus par les capteurs : {string.Join(" | ", _services.Sensors.Hardware.Select(h => $"{h.Name} [{h.Category}]"))}");
        Line($"Résumé accueil : CPU {_main.Hub.CpuTemp}, GPU {_main.Hub.GpuTemp}, charge {_main.Hub.CpuLoad}, puissance {_main.Hub.CpuPower}");
    }

    private void Capture(string path)
    {
        _window.UpdateLayout();
        if (_window.Content is not FrameworkElement root) return;
        double w = root.ActualWidth, h = root.ActualHeight;
        if (w < 1 || h < 1) throw new InvalidOperationException("fenêtre vide");

        var dpi = VisualTreeHelper.GetDpi(root);
        var bmp = new RenderTargetBitmap(
            (int)Math.Ceiling(w * dpi.DpiScaleX), (int)Math.Ceiling(h * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);

        // Le fond est porté par la fenêtre : on le dessine sous le contenu
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0A, 0x0D, 0x14)), null, new Rect(0, 0, w, h)); // fond du bureau flouté, absent des captures
        }
        bmp.Render(visual);
        bmp.Render(root); // rendu direct de l'arbre visuel actuel (un VisualBrush pouvait montrer l'image précédente)

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private void WriteSummaryAndLog()
    {
        try
        {
            File.WriteAllText(Path.Combine(OutputDirectory, "resume.txt"), _summary.ToString(), Encoding.UTF8);
            var logs = new DirectoryInfo(_services.Paths.LogsDirectory);
            var latest = logs.Exists ? logs.GetFiles("*.log").OrderByDescending(f => f.LastWriteTime).FirstOrDefault() : null;
            latest?.CopyTo(Path.Combine(OutputDirectory, "journal.log"), overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Test auto : écriture du résumé", ex);
        }
    }

    private static async Task WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var end = DateTime.Now + timeout;
        while (!condition() && DateTime.Now < end)
            await Task.Delay(250);
    }

    private void Line(string text)
    {
        _summary.AppendLine(text);
        AppLog.Info("[autotest] " + text);
    }

    private static string Sanitize(string s) =>
        new string(s.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());

    private static string Esc(string s) => s.Replace(';', ',');

    private static string Num(double? v) => v is double d ? d.ToString("0.###", CultureInfo.GetCultureInfo("fr-FR")) : "";
}
