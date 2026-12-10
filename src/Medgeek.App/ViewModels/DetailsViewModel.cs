using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core;
using Medgeek.Core.Details;
using Medgeek.Core.Formatting;
using Medgeek.Core.Logging;
using Medgeek.Hardware.Details;

namespace Medgeek.App.ViewModels;

/// <summary>Ligne du tableau SMART.</summary>
public sealed record SmartRow(string Id, string Name, string Current, string Worst, string Threshold, string Raw, Severity Status);

/// <summary>Carte d'un disque : verdict, compteurs Windows et tableau SMART.</summary>
public sealed class DiskCard
{
    public DiskCard(DiskSmart d)
    {
        Model = d.Model;
        Health = DiskHealth.Compute(d.Attributes, d.Reliability);
        var sev = Health.Severity;
        Verdict = Health.State switch
        {
            "Bon" => "Bon",
            "Prudence" => "Prudence — défauts détectés, sauvegarder les données",
            "Mauvais" => "Mauvais — remplacer le disque",
            _ => "Inconnu — le disque ne renvoie pas de données SMART",
        };
        VerdictSeverity = sev;
        var r = d.Reliability;
        var info = new List<InfoRow>();
        if (r?.Temperature is int t) info.Add(new("Température", $"{t} °C" + (r.TemperatureMax is int tm ? $" (maximum constructeur {tm} °C)" : "")));
        info.Insert(0, new("Type", Health.IsSsd ? "SSD" : "Disque dur (plateaux)"));
        if (r?.WearPercent is int w && Health.IsSsd) info.Add(new("Usure (SSD)", $"{w} % — durée de vie restante environ {100 - w} %"));
        if (r?.PowerOnHours is long h) info.Add(new("Heures d'utilisation", $"{h:N0} h (≈ {h / 24.0 / 365:0.0} an(s) allumé)".Replace(' ', ' ')));
        if (Health.WrittenTb is double tb) info.Add(new("Données écrites", $"{tb:0.0} To"));
        if (r?.StartStopCycles is long c) info.Add(new("Démarrages", $"{c:N0}".Replace(' ', ' ')));
        if (r?.ReadErrorsUncorrected is long re) info.Add(new("Erreurs de lecture non corrigées", re.ToString()));
        if (r?.WriteErrorsUncorrected is long we) info.Add(new("Erreurs d'écriture non corrigées", we.ToString()));
        Info = info;
        Rows = d.Attributes.Select(a => new SmartRow(a.IdHex, a.Name, a.Current.ToString(), a.Worst.ToString(),
            a.Threshold > 0 ? a.Threshold.ToString() : "—", SmartParser.RawText(a), a.Status)).ToList();
    }

    public string Model { get; }
    public DiskHealthResult Health { get; }
    public string HealthPercent => Health.Percent is int p ? $"{p} %" : "—";
    public string HealthState => Health.State;
    public string Lifetime => Health.Lifetime;
    public string Explanation => Health.Explanation;
    public string Verdict { get; }
    public Severity VerdictSeverity { get; }
    public IReadOnlyList<InfoRow> Info { get; }
    public IReadOnlyList<SmartRow> Rows { get; }
    public bool HasSmart => Rows.Count > 0;
    public string NoSmartText => "Pas de tableau SMART ATA (disque NVMe, USB ou contrôleur RAID) : seuls les compteurs de Windows sont affichés.";
}

/// <summary>Page « Détails » : informations poussées façon Speccy et UserDiag.</summary>
public sealed partial class DetailsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly ComponentsViewModel _components;
    private Task? _loadTask;
    private CancellationTokenSource? _cts;

    public DetailsViewModel(AppServices services, ComponentsViewModel components)
    {
        _services = services;
        _components = components;
    }

    public ComponentsViewModel Components => _components;

    public IReadOnlyList<string> Tabs { get; } = ["Résumé", "Processeur", "Disques", "Réseau", "Windows", "Batterie"];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSummary), nameof(ShowCpu), nameof(ShowDisks), nameof(ShowNetwork), nameof(ShowWindows), nameof(ShowBattery))]
    private string _selectedTab = "Résumé";
    public bool ShowSummary => SelectedTab == "Résumé";
    public bool ShowCpu => SelectedTab == "Processeur";
    public bool ShowDisks => SelectedTab == "Disques";
    public bool ShowNetwork => SelectedTab == "Réseau";
    public bool ShowWindows => SelectedTab == "Windows";
    public bool ShowBattery => SelectedTab == "Batterie";

    public ObservableCollection<InfoSection> CpuSections { get; } = [];
    public ObservableCollection<DiskCard> Disks { get; } = [];
    public ObservableCollection<InfoSection> NetworkSections { get; } = [];
    public ObservableCollection<ConnectionStep> ConnectionSteps { get; } = [];
    public ObservableCollection<InfoSection> WindowsSections { get; } = [];
    public ObservableCollection<InfoSection> BatterySections { get; } = [];

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(TestConnectionCommand), nameof(BatteryReportCommand))]
    private bool _isBusy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _connectionStatus = "Le test vérifie la box, Internet, le DNS, l'accès aux sites et mesure le débit (environ 20 s).";
    [ObservableProperty] private bool _hasBattery;

    private bool CanRun() => !IsBusy;

    public Task EnsureLoadedAsync() => _loadTask ??= RefreshAsync();

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            Status = "Lecture du matériel…";
            await _components.EnsureLoadedAsync();
            var sheet = _components.LastSheet;

            // Processeur
            var cpu = await Task.Run(DetailsCollector.ReadCpu);
            CpuSections.Clear();
            foreach (var c in sheet?.Cpus ?? [])
                CpuSections.Add(new InfoSection("", c.Name,
                [
                    new("Fabricant", cpu.Vendor.Length > 0 ? cpu.Vendor : c.Manufacturer),
                    new("Cœurs / threads", $"{c.Cores} / {c.Threads}"),
                    new("Fréquence", $"{c.BaseClockMhz} MHz de base" + (c.MaxClockMhz > c.BaseClockMhz ? $", {c.MaxClockMhz} MHz annoncés" : "")),
                    new("Socket", c.Socket),
                    new("Famille / modèle / révision", $"{cpu.Family:X} / {cpu.Model:X} / {cpu.Stepping:X} (hexadécimal)"),
                    new("Microcode", cpu.Microcode == "—" ? "non communiqué par Windows" : cpu.Microcode),
                    new("Cache L1", cpu.L1Kb > 0 ? Units.FormatBytes(cpu.L1Kb * 1024) : "—"),
                    new("Cache L2", Units.FormatBytes(c.L2CacheKb * 1024)),
                    new("Cache L3", Units.FormatBytes(c.L3CacheKb * 1024)),
                    new("Virtualisation", cpu.HardwareVirtualization ? "Prise en charge par le processeur" : "Non prise en charge"),
                ]));
            CpuSections.Add(new InfoSection("", "Jeux d'instructions", [new("Pris en charge", string.Join("  ·  ", cpu.Instructions))]));

            // Disques
            Status = "Lecture SMART des disques…";
            _cts = new CancellationTokenSource();
            var disks = await DetailsCollector.ReadDisksAsync(_cts.Token);
            Disks.Clear();
            foreach (var d in disks) Disks.Add(new DiskCard(WithSensors(d)));

            // Réseau
            FillNetwork();

            // Windows
            Status = "Licence et sécurité de Windows…";
            var lic = await Task.Run(DetailsCollector.ReadLicense);
            var sec = await Task.Run(DetailsCollector.ReadSecurity);
            WindowsSections.Clear();
            if (sheet?.System is { } sys)
                WindowsSections.Add(new InfoSection("", "Windows",
                [
                    new("Édition", sys.OsName),
                    new("Version", $"{sys.OsVersion} (build {sys.OsBuild})"),
                    new("Installé le", sys.InstallDate?.ToString("dd/MM/yyyy") ?? "—"),
                    new("Architecture", sys.Is64Bit ? "64 bits" : "32 bits"),
                ]));
            WindowsSections.Add(new InfoSection("", "Licence", LicenseRows(lic)));
            WindowsSections.Add(new InfoSection("", "Sécurité et compatibilité Windows 11", SecurityRows(sec)));

            // Batterie
            BatterySections.Clear();
            foreach (var b in sheet?.Batteries ?? [])
                BatterySections.Add(new InfoSection("", b.Name.Length > 0 ? b.Name : "Batterie",
                [
                    new("Capacité d'origine", b.DesignCapacityMwh is long dc ? $"{dc / 1000.0:0.0} Wh" : "—"),
                    new("Capacité actuelle", b.FullChargeCapacityMwh is long fc ? $"{fc / 1000.0:0.0} Wh" : "—"),
                    new("Usure", b.WearPercent is double w ? $"{w:0} %" + (w >= 40 ? " — à remplacer" : w >= 20 ? " — usure notable" : " — bon état") : "—"),
                    new("Cycles de charge", b.CycleCount is int cy && cy > 0 ? cy.ToString() : "non communiqué"),
                ]));
            HasBattery = BatterySections.Count > 0;

            Status = $"Analysé à {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Détails du PC", ex);
            Status = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Les compteurs de Windows renvoient souvent une usure de 0 % sur les SSD NVMe : on préfère les valeurs SMART
    /// lues par les capteurs (durée de vie restante, heures, température), comme le diagnostic.
    /// </summary>
    private DiskSmart WithSensors(DiskSmart d)
    {
        try
        {
            static string N(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
            var key = N(d.Model);
            var readings = _services.Sensors.Latest
                .Where(r => r.Category == Medgeek.Core.Sensors.HardwareCategory.Storage && key.Length > 0
                            && (N(r.HardwareName).Contains(key) || key.Contains(N(r.HardwareName))))
                .ToList();
            if (readings.Count == 0) return d;
            double? life = readings.FirstOrDefault(r => r.Kind == Medgeek.Core.Sensors.SensorKind.Level && r.Name.Contains("Life", StringComparison.OrdinalIgnoreCase))?.Value;
            double? hours = readings.FirstOrDefault(r => r.Name.Contains("Power On Hours", StringComparison.OrdinalIgnoreCase))?.Value;
            double? temp = readings.Where(r => r.Kind == Medgeek.Core.Sensors.SensorKind.Temperature).Select(r => (double?)r.Value).FirstOrDefault();
            var rel = d.Reliability ?? new ReliabilityInfo(d.Model, null, null, null, null, null, null, null);
            rel = rel with
            {
                WearPercent = life is double l ? (int)Math.Round(100 - l) : rel.WearPercent,
                PowerOnHours = hours is double h ? (long)h : rel.PowerOnHours,
                Temperature = rel.Temperature ?? (temp is double t ? (int)Math.Round(t) : null),
            };
            return d with { Reliability = rel };
        }
        catch (Exception ex)
        {
            AppLog.Warn("Santé disque : capteurs", ex);
            return d;
        }
    }

    private void FillNetwork()
    {
        NetworkSections.Clear();
        foreach (var n in DetailsCollector.ReadNetwork().Where(n => n.Type is "Wi-Fi" or "Ethernet (câble)" && !DetailsCollector.IsVirtualAdapter(n.Description)))
        {
            var rows = new List<InfoRow>
            {
                new("Type", n.Type),
                new("État", n.Up ? "Connectée" + (n.SpeedMbps > 0 ? $" — {n.SpeedMbps} Mb/s" : "") : "Déconnectée"),
                new("Adresse MAC", n.Mac.Length > 0 ? n.Mac : "—"),
            };
            if (n.IPv4.Count > 0) rows.Add(new("IPv4", string.Join(", ", n.IPv4) + (n.Dhcp ? " (automatique)" : " (fixe)")));
            if (n.IPv6.Count > 0) rows.Add(new("IPv6", string.Join(", ", n.IPv6.Take(2))));
            if (n.Gateways.Count > 0) rows.Add(new("Passerelle", string.Join(", ", n.Gateways)));
            if (n.Dns.Count > 0) rows.Add(new("DNS", string.Join(", ", n.Dns.Take(4))));
            NetworkSections.Add(new InfoSection(n.Type == "Wi-Fi" ? "" : "", n.Description, rows));
        }
    }

    private static List<InfoRow> LicenseRows(LicenseInfo? l)
    {
        if (l is null) return [new("État", "Impossible de lire la licence")];
        var rows = new List<InfoRow>
        {
            new("État", l.StatusText),
            new("Produit", l.Name),
            new("Type de licence", l.Channel),
            new("Clé installée", "…" + l.PartialKey),
            new("Clé dans le BIOS", l.FirmwareKeyEnding is null ? "aucune" : "oui (…" + l.FirmwareKeyEnding + ")"),
        };
        if (l.KmsServer is not null) rows.Add(new("Serveur KMS", l.KmsServer));
        if (Licensing.IsSuspiciousKms(l))
            rows.Add(new("Attention", "Activation KMS sur un PC qui n'est pas en entreprise : probablement un activateur pirate (KMSPico…). Proposer une licence légale au client."));
        return rows;
    }

    private static List<InfoRow> SecurityRows(SecurityInfo s)
    {
        static string YesNo(bool? v, string yes = "Activé", string no = "Désactivé") => v switch { true => yes, false => no, _ => "Inconnu" };
        var tpm2 = s.TpmVersion?.StartsWith('2') == true;
        var uefi = s.FirmwareMode == "UEFI";
        return
        [
            new("Démarrage", s.FirmwareMode),
            new("Secure Boot", YesNo(s.SecureBoot)),
            new("Puce TPM", s.TpmVersion is null ? "Absente ou désactivée dans le BIOS" : $"Version {s.TpmVersion}" + (s.TpmReady == true ? ", prête" : ", pas prête")),
            new("Virtualisation (BIOS)", YesNo(s.Virtualization)),
            new("Hyperviseur actif", YesNo(s.HyperVisorPresent, "Oui (Hyper-V, WSL, sécurité basée sur la virtualisation)", "Non")),
            new("BitLocker sur C:", YesNo(s.BitLocker, "Activé — noter la clé de récupération avant toute intervention sur le disque", "Non")),
            new("Windows 11", tpm2 && uefi ? "TPM 2.0 et UEFI présents (vérifier aussi la génération du processeur)"
                : "Non compatible en l'état : " + string.Join(", ", new[] { tpm2 ? null : "TPM 2.0 absent", uefi ? null : "démarrage en BIOS hérité" }.Where(x => x is not null))),
        ];
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task TestConnectionAsync()
    {
        IsBusy = true;
        ConnectionSteps.Clear();
        _cts = new CancellationTokenSource();
        try
        {
            ConnectionStatus = "Test en cours…";
            var steps = await ConnectionTester.RunAsync(new Progress<ConnectionStep>(s => ConnectionSteps.Add(s)), _cts.Token);
            var worst = steps.Count == 0 ? Severity.Unknown : steps.Max(s => s.Severity);
            ConnectionStatus = worst switch
            {
                Severity.Critical => "Connexion en défaut : voir l'étape en rouge.",
                Severity.Warning => "Connexion fonctionnelle mais perfectible.",
                _ => "Connexion en bon état.",
            };
            FillNetwork();
        }
        catch (OperationCanceledException) { ConnectionStatus = "Test interrompu."; }
        catch (Exception ex)
        {
            AppLog.Warn("Test de connexion", ex);
            ConnectionStatus = "Erreur : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Rapport de batterie détaillé de Windows (historique de capacité, cycles d'usage).</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task BatteryReportAsync()
    {
        IsBusy = true;
        try
        {
            Directory.CreateDirectory(_services.Paths.LogsDirectory);
            var file = Path.Combine(_services.Paths.LogsDirectory, $"batterie-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}.html");
            var r = await Medgeek.Core.Processes.ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                $"/batteryreport /output \"{file}\"", CancellationToken.None, TimeSpan.FromMinutes(1));
            if (!File.Exists(file)) { Status = "Rapport de batterie impossible : " + r.Output.Trim(); return; }
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            Status = $"Rapport de batterie enregistré dans logs\\{Path.GetFileName(file)}.";
        }
        catch (Exception ex)
        {
            AppLog.Warn("Rapport de batterie", ex);
            Status = "Rapport de batterie impossible : " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Texte pour le test automatique.</summary>
    public string Report()
    {
        var sb = new System.Text.StringBuilder();
        void Sections(string title, IEnumerable<InfoSection> secs)
        {
            sb.AppendLine("== " + title);
            foreach (var s in secs)
            {
                sb.AppendLine("-- " + s.Title);
                foreach (var r in s.Rows) sb.AppendLine($"  {r.Label} : {r.Value}");
            }
        }
        Sections("Processeur", CpuSections);
        sb.AppendLine("== Disques");
        foreach (var d in Disks)
        {
            sb.AppendLine($"-- {d.Model} : {d.Verdict}");
            foreach (var i in d.Info) sb.AppendLine($"  {i.Label} : {i.Value}");
            foreach (var r in d.Rows) sb.AppendLine($"  [{r.Id}] {r.Name} : {r.Current}/{r.Worst}/{r.Threshold} brut {r.Raw} ({r.Status})");
        }
        Sections("Réseau", NetworkSections);
        Sections("Windows", WindowsSections);
        Sections("Batterie", BatterySections);
        return sb.ToString();
    }
}
