namespace Medgeek.Core.Sensors;

/// <summary>Famille de matériel à laquelle appartient un capteur.</summary>
public enum HardwareCategory
{
    Any = 0,
    Cpu,
    Gpu,
    Memory,
    Motherboard,
    Storage,
    Battery,
    Psu,
    Network,
    Controller,
    Other,
}

/// <summary>Type de mesure d'un capteur.</summary>
public enum SensorKind
{
    Other = 0,
    Temperature,
    Clock,
    Load,
    Fan,
    Voltage,
    Current,
    Power,
    Control,
    Level,
    Data,
    Throughput,
    Factor,
}

/// <summary>Une lecture instantanée d'un capteur.</summary>
/// <param name="Id">Identifiant unique et stable du capteur (fourni par la source).</param>
/// <param name="HardwareName">Nom du composant (ex. "AMD Ryzen 7 5800X").</param>
/// <param name="Category">Famille du composant.</param>
/// <param name="Name">Nom du capteur (ex. "Core (Tctl/Tdie)").</param>
/// <param name="Kind">Type de mesure.</param>
/// <param name="Value">Valeur actuelle, null si indisponible.</param>
/// <param name="Min">Minimum observé depuis le début.</param>
/// <param name="Max">Maximum observé depuis le début.</param>
public sealed record SensorReading(
    string Id,
    string HardwareName,
    HardwareCategory Category,
    string Name,
    SensorKind Kind,
    double? Value,
    double? Min,
    double? Max);
