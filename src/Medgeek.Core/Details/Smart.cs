namespace Medgeek.Core.Details;

/// <summary>Un attribut SMART d'un disque SATA (tableau façon Speccy / CrystalDiskInfo).</summary>
public sealed record SmartAttribute(int Id, string Name, int Current, int Worst, int Threshold, long Raw)
{
    /// <summary>Hexadécimal de l'identifiant (« 05 », « C2 »…).</summary>
    public string IdHex => Id.ToString("X2");

    public Severity Status => SmartNames.Evaluate(this);
}

/// <summary>Compteurs de fiabilité Windows (tous disques, y compris NVMe).</summary>
public sealed record ReliabilityInfo(
    string Disk,
    int? Temperature,
    int? TemperatureMax,
    int? WearPercent,
    long? PowerOnHours,
    long? ReadErrorsUncorrected,
    long? WriteErrorsUncorrected,
    long? StartStopCycles);

public static class SmartParser
{
    /// <summary>
    /// Décode « VendorSpecific » de MSStorageDriver_FailurePredictData (512 octets : 2 octets de version
    /// puis 30 entrées de 12 octets : id, drapeaux (2), valeur, pire, brut (6), réservé) et les seuils
    /// de MSStorageDriver_FailurePredictThresholds (2 octets puis 30 × [id, seuil, 10 réservés]).
    /// </summary>
    public static List<SmartAttribute> Parse(byte[]? data, byte[]? thresholds)
    {
        var list = new List<SmartAttribute>();
        if (data is null || data.Length < 14) return list;
        var limits = new Dictionary<int, int>();
        if (thresholds is not null)
            for (int off = 2; off + 12 <= thresholds.Length && off < 2 + 30 * 12; off += 12)
                if (thresholds[off] != 0) limits[thresholds[off]] = thresholds[off + 1];

        for (int off = 2; off + 12 <= data.Length && off < 2 + 30 * 12; off += 12)
        {
            int id = data[off];
            if (id == 0) continue;
            int current = data[off + 3], worst = data[off + 4];
            long raw = 0;
            for (int i = 5; i >= 0; i--) raw = (raw << 8) | data[off + 5 + i];
            list.Add(new SmartAttribute(id, SmartNames.Name(id), current, worst, limits.GetValueOrDefault(id), raw));
        }
        return list;
    }

    /// <summary>Valeur brute lisible (températures : octet bas ; heures : 32 bits bas).</summary>
    public static string RawText(SmartAttribute a) => a.Id switch
    {
        190 or 194 => $"{a.Raw & 0xFF} °C",
        9 => $"{a.Raw & 0xFFFFFFFF:N0} h".Replace(' ', ' '),
        _ => a.Raw.ToString("N0").Replace(' ', ' '),
    };
}

public static class SmartNames
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [1] = "Taux d'erreurs de lecture",
        [2] = "Performances de débit",
        [3] = "Temps de mise en rotation",
        [4] = "Démarrages / arrêts",
        [5] = "Secteurs réalloués",
        [7] = "Erreurs de positionnement",
        [8] = "Performances de positionnement",
        [9] = "Heures de fonctionnement",
        [10] = "Tentatives de rotation",
        [11] = "Tentatives de calibrage",
        [12] = "Mises sous tension",
        [160] = "Secteurs illisibles",
        [161] = "Blocs de réserve valides",
        [163] = "Blocs défectueux initiaux",
        [164] = "Effacements totaux",
        [165] = "Effacements maximum",
        [166] = "Effacements minimum",
        [167] = "Effacements moyens",
        [168] = "Effacements maximum (spéc.)",
        [169] = "Durée de vie restante",
        [170] = "Blocs de réserve disponibles",
        [171] = "Échecs de programmation",
        [172] = "Échecs d'effacement",
        [173] = "Usure (nivellement)",
        [174] = "Coupures de courant imprévues",
        [175] = "Échecs de programmation (puce)",
        [177] = "Nivellement d'usure",
        [179] = "Blocs de réserve utilisés",
        [180] = "Blocs de réserve restants",
        [181] = "Échecs de programmation",
        [182] = "Échecs d'effacement",
        [183] = "Rétrogradations SATA",
        [184] = "Erreurs de bout en bout",
        [187] = "Erreurs non corrigibles",
        [188] = "Délais de commande dépassés",
        [189] = "Écritures en vol haut",
        [190] = "Température du flux d'air",
        [191] = "Chocs détectés",
        [192] = "Arrêts brutaux",
        [193] = "Cycles de chargement des têtes",
        [194] = "Température",
        [195] = "Erreurs corrigées (ECC)",
        [196] = "Événements de réallocation",
        [197] = "Secteurs en attente",
        [198] = "Secteurs non corrigibles",
        [199] = "Erreurs CRC (câble)",
        [200] = "Erreurs d'écriture",
        [202] = "Durée de vie consommée",
        [206] = "Hauteur de vol",
        [210] = "Échecs de vérification RAID",
        [220] = "Décalage du disque",
        [222] = "Heures de chargement",
        [223] = "Tentatives de chargement",
        [225] = "Cycles de chargement",
        [226] = "Temps de chargement",
        [230] = "Amplitude des têtes / santé",
        [231] = "Durée de vie restante (SSD)",
        [232] = "Réserve disponible",
        [233] = "Usure du support",
        [234] = "Lectures / effacements",
        [235] = "Blocs libres",
        [240] = "Heures de vol des têtes",
        [241] = "Données écrites (LBA)",
        [242] = "Données lues (LBA)",
        [246] = "Écritures totales hôte",
        [247] = "Pages écrites hôte",
        [248] = "Pages écrites (FTL)",
        [249] = "Écritures NAND",
        [250] = "Erreurs de relecture",
        [254] = "Protection contre les chutes",
    };

    public static string Name(int id) => Names.TryGetValue(id, out var n) ? n : $"Attribut constructeur {id}";

    /// <summary>Attributs dont la valeur brute non nulle trahit des défauts physiques.</summary>
    private static readonly HashSet<int> BadIfRaw = [5, 187, 196, 197, 198];

    public static Severity Evaluate(SmartAttribute a)
    {
        if (a.Threshold > 0 && a.Current > 0 && a.Current <= a.Threshold) return Severity.Critical;
        if (BadIfRaw.Contains(a.Id) && (a.Raw & 0xFFFFFFFF) > 0)
            return (a.Raw & 0xFFFFFFFF) >= 50 ? Severity.Critical : Severity.Warning;
        if (a.Id == 199 && (a.Raw & 0xFFFFFFFF) > 0) return Severity.Info; // câble ou connecteur, rarement le disque
        if (a.Id is 194 or 190 && (a.Raw & 0xFF) >= 60) return Severity.Warning;
        return Severity.Ok;
    }

    /// <summary>Verdict global d'un disque à partir de ses attributs.</summary>
    public static (Severity Severity, string Text) Verdict(IReadOnlyList<SmartAttribute> attrs, ReliabilityInfo? rel)
    {
        var worst = attrs.Count == 0 ? Severity.Ok : attrs.Max(a => a.Status);
        if (rel?.WearPercent is >= 90) worst = Severity.Critical;
        else if (rel?.WearPercent is >= 70 && worst < Severity.Warning) worst = Severity.Warning;
        if (rel?.ReadErrorsUncorrected is > 0 || rel?.WriteErrorsUncorrected is > 0)
            worst = worst < Severity.Warning ? Severity.Warning : worst;

        var text = worst switch
        {
            Severity.Critical => "Mauvais — sauvegarder les données et remplacer le disque",
            Severity.Warning => "Prudence — défauts détectés, à surveiller",
            _ => attrs.Count == 0 && rel is null ? "Inconnu — le disque ne renvoie pas de données SMART" : "Bon",
        };
        return (worst, text);
    }
}
