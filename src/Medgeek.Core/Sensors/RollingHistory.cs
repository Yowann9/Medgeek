namespace Medgeek.Core.Sensors;

/// <summary>
/// Historique circulaire de taille fixe (pour les mini-graphiques).
/// Non thread-safe : à utiliser depuis un seul thread.
/// </summary>
public sealed class RollingHistory
{
    private readonly double[] _buffer;
    private int _start;
    private int _count;

    public RollingHistory(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new double[capacity];
    }

    public int Capacity => _buffer.Length;
    public int Count => _count;

    /// <summary>Ajoute une valeur ; la plus ancienne est écrasée si le tampon est plein.</summary>
    public void Add(double value)
    {
        if (_count < _buffer.Length)
        {
            _buffer[(_start + _count) % _buffer.Length] = value;
            _count++;
        }
        else
        {
            _buffer[_start] = value;
            _start = (_start + 1) % _buffer.Length;
        }
    }

    /// <summary>Copie des valeurs, de la plus ancienne à la plus récente.</summary>
    public double[] ToArray()
    {
        var result = new double[_count];
        for (int i = 0; i < _count; i++)
            result[i] = _buffer[(_start + i) % _buffer.Length];
        return result;
    }
}
