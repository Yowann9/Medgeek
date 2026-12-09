using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medgeek.App.Services;
using Medgeek.Core.Formatting;
using Medgeek.Core.Logging;
using Medgeek.Core.Utilities;
using Medgeek.Utilities;

namespace Medgeek.App.ViewModels;

/// <summary>Ligne de l'analyseur d'espace : un dossier ou un fichier avec sa part.</summary>
public sealed class SpaceRow
{
    public SpaceRow(string name, string path, long size, long parent, string detail, FolderNode? node)
    {
        Name = name; Path = path; Size = size; Detail = detail; Node = node;
        Ratio = UtilityRules.Share(size, parent);
    }
    public string Name { get; }
    public string Path { get; }
    public long Size { get; }
    public string SizeText => Units.FormatBytes(Size);
    public string Detail { get; }
    public FolderNode? Node { get; }
    public bool CanOpen => Node is { Children.Count: > 0 };
    public double Ratio { get; }
    public string Percent => $"{Ratio * 100:0.0} %";
    public GridLength BarWidth => new(Math.Max(Ratio, 0.002), GridUnitType.Star);
    public GridLength BarRest => new(1 - Math.Max(Ratio, 0.002), GridUnitType.Star);
}

/// <summary>Élément cochable (fichier en double, dossier vide, raccourci cassé).</summary>
public sealed partial class CheckRow : ObservableObject
{
    public CheckRow(string path, string title, string detail, bool selected, string group = "")
    {
        Path = path; Title = title; Detail = detail; _isSelected = selected; Group = group;
    }
    public string Path { get; }
    public string Title { get; }
    public string Detail { get; }
    public string Group { get; }
    [ObservableProperty] private bool _isSelected;
}

/// <summary>Entrée du menu contextuel (case = activée).</summary>
public sealed partial class ContextMenuRow : ObservableObject
{
    private readonly UtilitiesViewModel _owner;
    private bool _loading = true;

    public ContextMenuRow(ContextMenuEntry e, UtilitiesViewModel owner)
    {
        Entry = e;
        _owner = owner;
        IsEnabled = e.Enabled;
        _loading = false;
    }
    public ContextMenuEntry Entry { get; private set; }
    public string Name => Entry.Name;
    public string Scope => Entry.Scope + (Entry.IsHandler ? " · extension" : "");
    public string Target => Entry.Target;
    public bool FromMicrosoft => Entry.FromMicrosoft;

    [ObservableProperty] private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_loading) return;
        if (!_owner.ToggleContextMenu(this, value))
        {
            _loading = true;
            IsEnabled = !value;
            _loading = false;
        }
        else Entry = Entry with { Enabled = value };
    }
}

/// <summary>Extension de navigateur affichée.</summary>
public sealed class ExtensionRow
{
    public ExtensionRow(BrowserExtension e) => Extension = e;
    public BrowserExtension Extension { get; }
    public string Name => Extension.Name;
    public string Where => $"{Extension.Browser} · profil {Extension.Profile}";
    public string Origin => Extension.Origin + (Extension.FromStore ? " · magasin officiel" : "");
    public string State => Extension.Enabled ? "Activée" : "Désactivée";
    public string Id => Extension.Id;
    public Medgeek.Core.Severity Severity => Extension.FromStore ? Medgeek.Core.Severity.Ok : Medgeek.Core.Severity.Warning;
}

/// <summary>Page « Utilitaires » : outils façon Glary Utilities.</summary>
public sealed partial class UtilitiesViewModel : ObservableObject
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;
    private DiskReport? _report;
    private readonly Stack<FolderNode> _path = new();

    public UtilitiesViewModel(AppServices services)
    {
        _services = services;
        Drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).Select(d => d.Name).ToList();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        SearchRoot = profile;
        DriverFolder = Path.Combine(services.Paths.BaseDirectory, "Sauvegardes-pilotes", $"{Environment.MachineName}_{DateTime.Now:yyyy-MM-dd}");
        // Doublons regroupés par groupe de fichiers identiques
        System.Windows.Data.CollectionViewSource.GetDefaultView(Duplicates)
            .GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(CheckRow.Group)));
    }

    public IReadOnlyList<string> Tabs { get; } = ["Espace disque", "Doublons", "Dossiers vides", "Raccourcis cassés", "Menu contextuel", "Extensions", "Pilotes"];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSpace), nameof(ShowDuplicates), nameof(ShowEmpty), nameof(ShowShortcuts), nameof(ShowContext), nameof(ShowExtensions), nameof(ShowDrivers), nameof(ShowSearchRoot))]
    private string _selectedTab = "Espace disque";
    public bool ShowSpace => SelectedTab == "Espace disque";
    public bool ShowDuplicates => SelectedTab == "Doublons";
    public bool ShowEmpty => SelectedTab == "Dossiers vides";
    public bool ShowShortcuts => SelectedTab == "Raccourcis cassés";
    public bool ShowContext => SelectedTab == "Menu contextuel";
    public bool ShowExtensions => SelectedTab == "Extensions";
    public bool ShowDrivers => SelectedTab == "Pilotes";
    public bool ShowSearchRoot => ShowDuplicates || ShowEmpty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(FindDuplicatesCommand), nameof(FindEmptyCommand), nameof(FindShortcutsCommand),
        nameof(RecycleCommand), nameof(LoadContextMenuCommand), nameof(LoadExtensionsCommand), nameof(BackupDriversCommand), nameof(RestoreDriversCommand))]
    private bool _isBusy;
    [ObservableProperty] private string _status = "Choisissez un outil.";

    private bool CanRun() => !IsBusy;

    partial void OnSelectedTabChanged(string value)
    {
        if (value == "Menu contextuel" && ContextMenu.Count == 0 && !IsBusy) LoadContextMenuCommand.Execute(null);
        if (value == "Extensions" && Extensions.Count == 0 && !IsBusy) LoadExtensionsCommand.Execute(null);
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    private async Task RunAsync(string label, Func<CancellationToken, Task> work)
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try { await work(_cts.Token); }
        catch (OperationCanceledException) { Status = $"{label} : interrompu."; }
        catch (Exception ex)
        {
            AppLog.Error($"Utilitaires : {label}", ex);
            Status = $"{label} : erreur — {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    private static string? PickFolder(string title)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    private static void Explore(string path)
    {
        try
        {
            var args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn($"Ouverture de {path}", ex); }
    }

    [RelayCommand]
    private void OpenInExplorer(string? path)
    {
        if (!string.IsNullOrEmpty(path)) Explore(path);
    }

    // ================================================================== Espace disque

    public IReadOnlyList<string> Drives { get; }
    public ObservableCollection<SpaceRow> SpaceRows { get; } = [];
    public ObservableCollection<SpaceRow> LargestFiles { get; } = [];
    public ObservableCollection<SpaceRow> ExtensionSizes { get; } = [];
    [ObservableProperty] private string _currentFolder = "";
    [ObservableProperty] private bool _canGoUp;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task AnalyzeAsync(string? root)
    {
        root ??= PickFolder("Dossier à analyser");
        if (root is null) return Task.CompletedTask;
        return RunAsync("Analyse de l'espace", async ct =>
        {
            Status = $"Analyse de {root}…";
            var progress = new Progress<string>(s => Status = s);
            _report = await Task.Run(() => FileTools.Analyze(root, progress, ct), ct);
            _path.Clear();
            Show(_report.Root);
            LargestFiles.Clear();
            foreach (var f in _report.LargestFiles.Take(40))
                LargestFiles.Add(new SpaceRow(Path.GetFileName(f.Path), f.Path, f.Size, _report.Root.Size, Path.GetDirectoryName(f.Path) ?? "", null));
            ExtensionSizes.Clear();
            foreach (var (ext, size, count) in _report.ByExtension.Take(12))
                ExtensionSizes.Add(new SpaceRow(ext, "", size, _report.Root.Size, $"{count:N0} fichier(s)", null));
            Status = $"{Units.FormatBytes(_report.Root.Size)} dans {_report.Root.Files:N0} fichiers et {_report.Folders:N0} dossiers."
                     + (_report.InaccessibleFolders > 0 ? $" {_report.InaccessibleFolders} dossier(s) inaccessible(s)." : "");
        });
    }

    private FolderNode? _current;

    private void Show(FolderNode node)
    {
        _current = node;
        CurrentFolder = node.Path;
        CanGoUp = _path.Count > 0;
        SpaceRows.Clear();
        foreach (var c in node.Children.Take(200))
            SpaceRows.Add(new SpaceRow(c.Name, c.Path, c.Size, node.Size, $"{c.Files:N0} fichier(s)" + (c.Inaccessible ? " · accès refusé" : ""), c));
        var inFolder = node.Size - node.Children.Sum(c => c.Size);
        if (inFolder > 0)
            SpaceRows.Add(new SpaceRow("(fichiers de ce dossier)", node.Path, inFolder, node.Size, "", null));
    }

    [RelayCommand]
    private void OpenFolderNode(SpaceRow? row)
    {
        if (row?.Node is not { Children.Count: > 0 } n || _current is null) return;
        _path.Push(_current);
        Show(n);
    }

    [RelayCommand]
    private void GoUp()
    {
        if (_path.Count == 0) return;
        Show(_path.Pop());
    }

    // ================================================================== Doublons, dossiers vides, raccourcis

    [ObservableProperty] private string _searchRoot = "";
    public IReadOnlyList<string> MinSizes { get; } = ["100 Ko", "1 Mo", "10 Mo", "100 Mo"];
    [ObservableProperty] private string _selectedMinSize = "1 Mo";
    public ObservableCollection<CheckRow> Duplicates { get; } = [];
    public ObservableCollection<CheckRow> EmptyFolders { get; } = [];
    public ObservableCollection<CheckRow> Shortcuts { get; } = [];

    [RelayCommand]
    private void ChooseRoot()
    {
        if (PickFolder("Dossier où chercher") is { } f) SearchRoot = f;
    }

    private long MinSizeBytes => SelectedMinSize switch
    {
        "100 Ko" => 100 * 1024,
        "10 Mo" => 10L * 1024 * 1024,
        "100 Mo" => 100L * 1024 * 1024,
        _ => 1024 * 1024,
    };

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task FindDuplicatesAsync() => RunAsync("Doublons", async ct =>
    {
        var progress = new Progress<string>(s => Status = s);
        var groups = await Task.Run(() => FileTools.FindDuplicates([SearchRoot], MinSizeBytes, progress, ct), ct);
        Duplicates.Clear();
        int n = 0;
        foreach (var g in groups.Take(500))
        {
            n++;
            var keeper = UtilityRules.Keeper(g.Files);
            foreach (var f in g.Files.OrderBy(f => f != keeper))
                Duplicates.Add(new CheckRow(f.Path, Path.GetFileName(f.Path),
                    $"{Units.FormatBytes(f.Size)} · modifié le {f.LastWrite:dd/MM/yyyy}" + (f == keeper ? " · exemplaire gardé" : ""),
                    selected: f != keeper, group: $"Groupe {n} — {g.Files.Count} copies identiques, {Units.FormatBytes(g.Wasted)} récupérables"));
        }
        Status = groups.Count == 0 ? "Aucun doublon trouvé."
            : $"{groups.Count} groupe(s) de fichiers identiques, {Units.FormatBytes(groups.Sum(g => g.Wasted))} récupérables. "
              + "Le plus ancien exemplaire de chaque groupe est gardé (décoché).";
    });

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task FindEmptyAsync() => RunAsync("Dossiers vides", async ct =>
    {
        var progress = new Progress<string>(s => Status = s);
        var found = await Task.Run(() => FileTools.FindEmptyFolders([SearchRoot], progress, ct), ct);
        EmptyFolders.Clear();
        foreach (var d in found) EmptyFolders.Add(new CheckRow(d, Path.GetFileName(d), d, true));
        Status = found.Count == 0 ? "Aucun dossier vide." : $"{found.Count} dossier(s) vide(s) (sans aucun fichier, sous-dossiers compris).";
    });

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task FindShortcutsAsync() => RunAsync("Raccourcis cassés", async ct =>
    {
        var found = await Task.Run(() => ShellTools.FindBrokenShortcuts(ct), ct);
        Shortcuts.Clear();
        foreach (var s in found)
            Shortcuts.Add(new CheckRow(s.Path, Path.GetFileNameWithoutExtension(s.Path),
                $"Cible : {s.Target}" + (s.DriveMissing ? " · lecteur absent (clé USB ou réseau ?) : vérifiez avant" : "") + $"\n{Path.GetDirectoryName(s.Path)}",
                !s.DriveMissing));
        Status = found.Count == 0 ? "Aucun raccourci cassé (Bureau, menu Démarrer, Démarrage, Envoyer vers)." : $"{found.Count} raccourci(s) vers une cible qui n'existe plus.";
    });

    /// <summary>Envoie à la Corbeille les éléments cochés de l'onglet courant.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RecycleAsync()
    {
        var list = ShowDuplicates ? Duplicates : ShowEmpty ? EmptyFolders : Shortcuts;
        var selected = list.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0) { Status = "Rien n'est coché."; return Task.CompletedTask; }
        if (ShowDuplicates)
        {
            // Sécurité : jamais tous les exemplaires d'un même groupe
            var whole = selected.GroupBy(r => r.Group).FirstOrDefault(g => g.Count() == Duplicates.Count(d => d.Group == g.Key));
            if (whole is not null)
            {
                MessageBox.Show($"Tous les exemplaires du « {whole.Key.Split(" —")[0]} » sont cochés : gardez-en au moins un.", "Doublons",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return Task.CompletedTask;
            }
        }
        var text = $"Envoyer {selected.Count} élément(s) à la Corbeille ?\n\n" + string.Join("\n", selected.Take(15).Select(r => "• " + r.Path))
                   + (selected.Count > 15 ? $"\n… et {selected.Count - 15} autre(s)" : "")
                   + "\n\nIls restent récupérables depuis la Corbeille tant qu'elle n'est pas vidée.";
        if (MessageBox.Show(text, "Corbeille", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return Task.CompletedTask;

        return RunAsync("Corbeille", async _ =>
        {
            var errors = await Task.Run(() => FileTools.Recycle(selected.Select(r => r.Path)));
            foreach (var r in selected.Where(r => !File.Exists(r.Path) && !Directory.Exists(r.Path))) list.Remove(r);
            Status = $"{selected.Count - errors.Count} élément(s) envoyé(s) à la Corbeille." + (errors.Count > 0 ? $" Échecs : {string.Join(" | ", errors.Take(3))}" : "");
        });
    }

    // ================================================================== Menu contextuel

    public ObservableCollection<ContextMenuRow> ContextMenu { get; } = [];
    [ObservableProperty] private bool _showWindowsEntries;
    private List<ContextMenuEntry> _contextAll = [];

    partial void OnShowWindowsEntriesChanged(bool value) => FillContextMenu();

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task LoadContextMenuAsync() => RunAsync("Menu contextuel", async _ =>
    {
        _contextAll = await Task.Run(ShellTools.ListContextMenu);
        FillContextMenu();
        var disabled = _contextAll.Count(e => !e.Enabled);
        Status = $"{_contextAll.Count(e => !e.FromMicrosoft)} entrée(s) ajoutée(s) par des programmes, {disabled} désactivée(s). "
                 + "Décochez pour masquer une entrée (réversible). Les extensions prennent effet après « Relancer l'Explorateur ».";
    });

    private void FillContextMenu()
    {
        ContextMenu.Clear();
        foreach (var e in _contextAll.Where(e => ShowWindowsEntries || !e.FromMicrosoft)) ContextMenu.Add(new ContextMenuRow(e, this));
    }

    internal bool ToggleContextMenu(ContextMenuRow row, bool enabled)
    {
        try
        {
            ShellTools.SetContextMenuEnabled(row.Entry, enabled);
            Status = $"« {row.Name} » {(enabled ? "réactivé" : "masqué")}.";
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Menu contextuel : {row.Name}", ex);
            Status = $"Impossible de modifier « {row.Name} » : {ex.Message}";
            return false;
        }
    }

    [RelayCommand]
    private async Task RestartExplorerAsync()
    {
        try { await Medgeek.Debloat.DebloatService.RestartExplorerAsync(); Status = "Explorateur relancé."; }
        catch (Exception ex) { Status = "Relance de l'Explorateur impossible : " + ex.Message; }
    }

    // ================================================================== Extensions

    public ObservableCollection<ExtensionRow> Extensions { get; } = [];

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task LoadExtensionsAsync() => RunAsync("Extensions", async _ =>
    {
        var list = await Task.Run(ShellTools.ListBrowserExtensions);
        Extensions.Clear();
        foreach (var e in list) Extensions.Add(new ExtensionRow(e));
        var odd = list.Count(e => !e.FromStore);
        Status = list.Count == 0 ? "Aucune extension trouvée (Chrome, Edge, Brave, Vivaldi, Opera, Firefox)."
            : $"{list.Count} extension(s)" + (odd > 0 ? $", dont {odd} hors magasin officiel (en orange) : à vérifier." : ".")
              + " Pour en retirer une, ouvrez la page des extensions du navigateur.";
    });

    [RelayCommand]
    private void OpenExtensionsPage(ExtensionRow? row)
    {
        if (row is null) return;
        try { ShellTools.OpenExtensionsPage(row.Extension.Browser); }
        catch (Exception ex) { Status = $"Ouverture de {row.Extension.Browser} impossible : {ex.Message}"; }
    }

    // ================================================================== Pilotes

    [ObservableProperty] private string _driverFolder = "";

    [RelayCommand]
    private void ChooseDriverFolder()
    {
        if (PickFolder("Dossier de sauvegarde des pilotes") is { } f)
            DriverFolder = Path.Combine(f, $"{Environment.MachineName}_{DateTime.Now:yyyy-MM-dd}");
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task BackupDriversAsync() => RunAsync("Sauvegarde des pilotes", async ct =>
    {
        Status = $"Export des pilotes vers {DriverFolder}… (une à deux minutes)";
        var count = await ShellTools.BackupDriversAsync(DriverFolder, ct);
        Status = $"{count} pilote(s) sauvegardé(s) dans {DriverFolder}. À garder avant une réinstallation de Windows.";
    });

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RestoreDriversAsync()
    {
        var folder = PickFolder("Dossier de sauvegarde à réinstaller");
        if (folder is null) return Task.CompletedTask;
        if (MessageBox.Show($"Installer tous les pilotes du dossier\n{folder}\n\nsur ce PC ?", "Restauration des pilotes",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return Task.CompletedTask;
        return RunAsync("Restauration des pilotes", async ct =>
        {
            Status = "Installation des pilotes… (plusieurs minutes)";
            await _services.EnsureRestorePointAsync();
            Status = await ShellTools.RestoreDriversAsync(folder, ct);
        });
    }

    [RelayCommand]
    private void OpenDriverFolder()
    {
        var parent = Directory.Exists(DriverFolder) ? DriverFolder : Path.GetDirectoryName(DriverFolder) ?? DriverFolder;
        Directory.CreateDirectory(parent);
        Explore(parent);
    }

    /// <summary>Résumé pour le test automatique (lecture seule).</summary>
    public async Task<string> SelfTestAsync()
    {
        var shortcuts = await Task.Run(() => ShellTools.FindBrokenShortcuts(CancellationToken.None));
        var menu = await Task.Run(ShellTools.ListContextMenu);
        var ext = await Task.Run(ShellTools.ListBrowserExtensions);
        return $"raccourcis cassés {shortcuts.Count}, menu contextuel {menu.Count(e => !e.FromMicrosoft)} entrée(s) tierces / {menu.Count} au total, "
               + $"extensions {ext.Count} ({string.Join(", ", ext.Take(6).Select(e => $"{e.Browser}:{e.Name}"))})";
    }
}
