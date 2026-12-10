namespace Medgeek.Core.Details;

/// <summary>Santé d'un disque façon CrystalDiskInfo : état, pourcentage et durée de vie estimée.</summary>
public sealed record DiskHealthResult(
    int? Percent,
    Severity Severity,
    string State,
    string Lifetime,
    string Explanation,
    bool IsSsd,
    double? WrittenTb);

public static class DiskHealth
{
    /// <summary>
    /// Calcule la santé :
    /// • SSD : pourcentage de vie restante (usure Windows, ou attributs 231 / 233 / 169 / 202 / 177 selon le fabricant) ;
    /// • disque dur : 100 % moins des pénalités pour les secteurs réalloués, en attente ou illisibles (comme CrystalDiskInfo,
    ///   dès qu'un de ces compteurs n'est pas nul l'état passe en « Prudence ») ;
    /// • seuil constructeur atteint : « Mauvais » quel que soit le reste.
    /// </summary>
    public static DiskHealthResult Compute(IReadOnlyList<SmartAttribute> attrs, ReliabilityInfo? rel, bool? ssdHint = null)
    {
        SmartAttribute? A(int id) => attrs.FirstOrDefault(a => a.Id == id);
        long Raw(int id) => (A(id)?.Raw ?? 0) & 0xFFFFFFFF;

        bool hasSpin = A(3) is not null || A(10) is not null || A(193) is not null && A(177) is null;
        bool isSsd = ssdHint ?? (!hasSpin && (attrs.Count == 0 || attrs.Any(a => a.Id is 169 or 173 or 177 or 202 or 231 or 233)));
        if (attrs.Count == 0 && ssdHint is null) isSsd = true; // NVMe : pas de SMART ATA

        bool thresholdHit = attrs.Any(a => a.Threshold > 0 && a.Current > 0 && a.Current <= a.Threshold);
        long realloc = Raw(5), pending = Raw(197), uncorr = Raw(198), reported = Raw(187);
        long hours = rel?.PowerOnHours ?? (A(9) is { } h ? h.Raw & 0xFFFFFFFF : 0);

        int? percent;
        var why = new List<string>();
        if (isSsd)
        {
            int? life = null;
            if (rel?.WearPercent is int w and >= 0 and <= 100) life = 100 - w;
            foreach (var id in new[] { 231, 233, 169, 177, 173 })
            {
                if (life is not null) break;
                if (A(id) is { Current: > 0 and <= 100 } a) life = a.Current;
            }
            if (life is null && A(202) is { } p202 && (p202.Raw & 0xFF) <= 100) life = 100 - (int)(p202.Raw & 0xFF);
            percent = life ?? (attrs.Count == 0 && rel is null ? null : 100);
            if (life is not null) why.Add($"durée de vie restante annoncée par le SSD : {life} %");
        }
        else
        {
            double p = 100;
            p -= Math.Min(60, realloc * 0.5 + (realloc > 0 ? 5 : 0));
            p -= Math.Min(50, pending * 5);
            p -= Math.Min(50, uncorr * 5);
            p -= Math.Min(20, reported * 2);
            percent = (int)Math.Max(1, Math.Round(p));
        }
        if (realloc > 0) why.Add($"{realloc} secteur(s) réalloué(s)");
        if (pending > 0) why.Add($"{pending} secteur(s) en attente");
        if (uncorr > 0) why.Add($"{uncorr} secteur(s) illisible(s)");
        if (reported > 0) why.Add($"{reported} erreur(s) non corrigible(s)");
        if (rel?.ReadErrorsUncorrected is > 0) why.Add($"{rel.ReadErrorsUncorrected} erreur(s) de lecture non corrigée(s)");
        if (thresholdHit) { why.Add("seuil d'alerte du fabricant atteint"); percent = Math.Min(percent ?? 10, 10); }

        Severity sev;
        string state;
        if (percent is null) { sev = Severity.Unknown; state = "Inconnu"; }
        else if (thresholdHit || percent <= 10 || uncorr >= 10 || pending >= 10) { sev = Severity.Critical; state = "Mauvais"; }
        else if (realloc > 0 || pending > 0 || uncorr > 0 || reported > 0 || percent < 70 || rel?.ReadErrorsUncorrected is > 0)
        { sev = Severity.Warning; state = "Prudence"; }
        else { sev = Severity.Ok; state = "Bon"; }

        double? writtenTb = WrittenTb(attrs);
        var lifetime = Lifetime(isSsd, percent, hours, sev);
        return new DiskHealthResult(percent, sev, state, lifetime,
            why.Count == 0 ? (sev == Severity.Ok ? "Aucun défaut relevé." : "") : string.Join(", ", why) + ".", isSsd, writtenTb);
    }

    /// <summary>Données écrites (attribut 241, en secteurs de 512 octets ou en unités de 32 Mo selon le fabricant).</summary>
    public static double? WrittenTb(IReadOnlyList<SmartAttribute> attrs)
    {
        var a = attrs.FirstOrDefault(x => x.Id == 241);
        if (a is null || a.Raw <= 0) return null;
        var bytes = a.Raw * 512.0;
        if (bytes < 1e11) bytes = a.Raw * 32.0 * 1024 * 1024; // certains SSD comptent en blocs de 32 Mo
        return bytes / 1e12;
    }

    /// <summary>Estimation de la durée de vie restante, au rythme d'utilisation constaté.</summary>
    public static string Lifetime(bool isSsd, int? percent, long hours, Severity sev)
    {
        if (sev == Severity.Critical) return "Fin de vie : remplacer le disque dès que possible";
        if (percent is null) return "Impossible à estimer (données absentes)";
        var used = 100 - percent.Value;
        if (isSsd)
        {
            if (hours <= 0) return percent >= 90 ? "Plusieurs années" : "Impossible à estimer";
            if (used <= 0) return "Plus de 10 ans au rythme actuel";
            var remainingHours = hours * (double)percent.Value / used;
            var years = remainingHours / (365.0 * 24 * Math.Max(0.1, UsageRatio(hours)));
            return years >= 10 ? "Plus de 10 ans au rythme actuel" : $"≈ {Math.Max(0.5, Math.Round(years * 2) / 2):0.#} an(s) au rythme actuel";
        }
        // Disque dur : l'usure mécanique dépend surtout de l'âge (≈ 5 ans / 40 000 h en usage normal).
        var age = hours / 8760.0;
        if (sev == Severity.Warning) return "Incertaine : des secteurs défectueux sont apparus, sauvegarder les données";
        if (hours >= 50_000) return $"Disque âgé ({hours / 1000:0} 000 h) : remplacement préventif conseillé";
        var left = Math.Max(0.5, (40_000 - hours) / 8760.0 / Math.Max(0.1, UsageRatio(hours)));
        return hours < 40_000 ? $"≈ {Math.Round(left):0} an(s) en usage normal" : "Usure avancée : prévoir le remplacement";
    }

    /// <summary>Part du temps où le PC est allumé (inconnue : on suppose 8 h par jour).</summary>
    private static double UsageRatio(long hours) => 8.0 / 24;
}
