using System.Buffers.Binary;

namespace Medgeek.Core.Diagnostics;

/// <summary>Un écran bleu retrouvé (minidump ou journal d'événements).</summary>
public sealed record BlueScreen(DateTime When, uint Code, ulong[] Parameters, string Source)
{
    public string CodeHex => $"0x{Code:X8}";
    public string Name => BugCheck.Name(Code);
    public string Hint => BugCheck.Hint(Code);
}

/// <summary>Lecture des minidumps et explication des codes d'arrêt.</summary>
public static class BugCheck
{
    /// <summary>
    /// Lit le code d'arrêt dans l'en-tête d'un fichier dump noyau (minidump ou MEMORY.DMP).
    /// Formats : "PAGEDU64" (Windows 64 bits) et "PAGEDUMP" (32 bits).
    /// </summary>
    /// <param name="header">Au moins les 0x80 premiers octets du fichier.</param>
    public static (uint Code, ulong[] Parameters)? ParseHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 0x60) return null;
        var sig = System.Text.Encoding.ASCII.GetString(header[..8]);
        if (sig == "PAGEDU64")
        {
            var code = BinaryPrimitives.ReadUInt32LittleEndian(header[0x38..]);
            var p = new ulong[4];
            for (int i = 0; i < 4; i++) p[i] = BinaryPrimitives.ReadUInt64LittleEndian(header[(0x40 + 8 * i)..]);
            return (code, p);
        }
        if (sig == "PAGEDUMP")
        {
            var code = BinaryPrimitives.ReadUInt32LittleEndian(header[0x20..]);
            var p = new ulong[4];
            for (int i = 0; i < 4; i++) p[i] = BinaryPrimitives.ReadUInt32LittleEndian(header[(0x24 + 4 * i)..]);
            return (code, p);
        }
        return null;
    }

    private static readonly Dictionary<uint, (string Name, string Hint)> Known = new()
    {
        [0x0A] = ("IRQL_NOT_LESS_OR_EQUAL", "Le plus souvent un pilote défectueux, parfois la RAM."),
        [0x1A] = ("MEMORY_MANAGEMENT", "Souvent la mémoire vive : tester la RAM (et désactiver l'XMP pour vérifier)."),
        [0x1E] = ("KMODE_EXCEPTION_NOT_HANDLED", "Pilote défectueux ou incompatible."),
        [0x3B] = ("SYSTEM_SERVICE_EXCEPTION", "Pilote (souvent graphique) ou fichier système endommagé."),
        [0x50] = ("PAGE_FAULT_IN_NONPAGED_AREA", "RAM, pilote ou antivirus en cause."),
        [0x7A] = ("KERNEL_DATA_INPAGE_ERROR", "Lecture disque impossible : vérifier le disque et ses câbles."),
        [0x77] = ("KERNEL_STACK_INPAGE_ERROR", "Lecture disque impossible : vérifier le disque."),
        [0x7E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "Pilote défectueux, à mettre à jour."),
        [0x9F] = ("DRIVER_POWER_STATE_FAILURE", "Pilote qui gère mal la veille : mettre à jour les pilotes (réseau, USB, graphique)."),
        [0xC2] = ("BAD_POOL_CALLER", "Pilote ou logiciel bas niveau (antivirus, VPN) défectueux."),
        [0x19] = ("BAD_POOL_HEADER", "Pilote défectueux ou RAM."),
        [0xD1] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "Pilote défectueux (souvent réseau)."),
        [0xEF] = ("CRITICAL_PROCESS_DIED", "Processus Windows essentiel arrêté : fichiers système ou disque à vérifier."),
        [0xF4] = ("CRITICAL_OBJECT_TERMINATION", "Disque système défaillant ou câble SATA."),
        [0x101] = ("CLOCK_WATCHDOG_TIMEOUT", "Processeur instable (surcadençage, BIOS, alimentation)."),
        [0x109] = ("CRITICAL_STRUCTURE_CORRUPTION", "Pilote défectueux ou RAM."),
        [0x116] = ("VIDEO_TDR_FAILURE", "Carte graphique ou son pilote : réinstaller le pilote, vérifier la température."),
        [0x117] = ("VIDEO_TDR_TIMEOUT_DETECTED", "Carte graphique ou son pilote."),
        [0x119] = ("VIDEO_SCHEDULER_INTERNAL_ERROR", "Pilote graphique."),
        [0x124] = ("WHEA_UNCORRECTABLE_ERROR", "Erreur matérielle : processeur, RAM, alimentation ou surcadençage."),
        [0x133] = ("DPC_WATCHDOG_VIOLATION", "Pilote bloqué (souvent stockage SATA/NVMe) : mettre à jour pilotes et firmware SSD."),
        [0x139] = ("KERNEL_SECURITY_CHECK_FAILURE", "Pilote incompatible ou RAM."),
        [0x13A] = ("KERNEL_MODE_HEAP_CORRUPTION", "Pilote défectueux (souvent graphique)."),
        [0x154] = ("UNEXPECTED_STORE_EXCEPTION", "Disque ou SSD défaillant."),
        [0x1000007E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED_M", "Pilote défectueux, à mettre à jour."),
        [0x1000008E] = ("KERNEL_MODE_EXCEPTION_NOT_HANDLED_M", "Pilote défectueux ou RAM."),
    };

    public static string Name(uint code) => Known.TryGetValue(code, out var k) ? k.Name : "Code inconnu";

    public static string Hint(uint code) =>
        Known.TryGetValue(code, out var k) ? k.Hint : "Analyser le minidump pour identifier le pilote en cause.";

    /// <summary>Le code pointe-t-il plutôt vers le matériel (RAM, CPU, disque, alimentation) ?</summary>
    public static bool IsHardwareRelated(uint code) =>
        code is 0x1A or 0x7A or 0x77 or 0xF4 or 0x101 or 0x124 or 0x154;
}
