using System.Text.RegularExpressions;

namespace Medgeek.Core.Diagnostics;

/// <summary>
/// Détecte une mémoire qui tourne sous sa vitesse nominale (profil XMP / EXPO / DOCP non activé).
/// La vitesse nominale est déduite de la référence des barrettes des grandes marques.
/// </summary>
public static partial class MemorySpeed
{
    /// <summary>Vitesse nominale (MT/s) lue dans la référence, ou null si inconnue.</summary>
    public static int? RatedFromPartNumber(string? partNumber)
    {
        var p = (partNumber ?? "").Trim().ToUpperInvariant();
        if (p.Length == 0) return null;

        // Corsair : CMK16GX4M2B3200C16, CMT64GX4M4C3200C16, CMH32GX5M2B6000C30
        var m = Corsair().Match(p);
        if (m.Success) return Plausible(int.Parse(m.Groups[1].Value));

        // G.Skill : F4-3600C16D-16GTZNC, F5-6000J3038F16GX2-TZ5RK
        m = GSkill().Match(p);
        if (m.Success) return Plausible(int.Parse(m.Groups[1].Value));

        // Kingston Fury / HyperX : KF432C16BB/8 → 3200, KF560C40BBK2-32 → 6000, KHX3200C16D4/8GX
        m = KingstonFury().Match(p);
        if (m.Success) return Plausible(int.Parse(m.Groups[1].Value) * 100);
        m = HyperX().Match(p);
        if (m.Success) return Plausible(int.Parse(m.Groups[1].Value));

        // Crucial Ballistix : BL8G32C16U4B → 3200
        m = Ballistix().Match(p);
        if (m.Success) return Plausible(int.Parse(m.Groups[1].Value) * 100);

        return null;
    }

    /// <summary>
    /// Vrai si la mémoire tourne nettement sous sa vitesse nominale (au moins 10 % plus lente).
    /// </summary>
    public static bool IsUnderRated(int configuredMts, int ratedMts) =>
        configuredMts > 0 && ratedMts > 0 && configuredMts < ratedMts * 0.9;

    private static int? Plausible(int mts) => mts is >= 1333 and <= 10000 ? mts : null;

    [GeneratedRegex(@"^CM[A-Z]{1,3}\d+GX\d+M\d+[A-Z](\d{4})C\d+")]
    private static partial Regex Corsair();

    [GeneratedRegex(@"^F[345]-(\d{4})[A-Z]")]
    private static partial Regex GSkill();

    [GeneratedRegex(@"^KF\d(\d{2})C\d+")]
    private static partial Regex KingstonFury();

    [GeneratedRegex(@"^KHX(\d{4})C\d+")]
    private static partial Regex HyperX();

    [GeneratedRegex(@"^BL[S]?\d+G(\d{2})C\d+")]
    private static partial Regex Ballistix();
}
