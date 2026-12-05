namespace TempMonitor;

/// <summary>
/// Fixed-capacity ring buffer of temperature samples. One float per sample, no per-sample
/// allocation, so recording in the background costs effectively nothing. NaN marks a gap
/// (sensor unavailable) so the graph can skip it.
/// </summary>
public sealed class History(int capacity)
{
    private readonly float[] _buf = new float[capacity];
    private int _start;   // index of the oldest sample
    private int _count;

    public int Capacity => _buf.Length;
    public int Count => _count;

    public void Add(float? value)
    {
        float v = value ?? float.NaN;
        if (_count < _buf.Length)
        {
            _buf[(_start + _count) % _buf.Length] = v;
            _count++;
        }
        else
        {
            _buf[_start] = v;
            _start = (_start + 1) % _buf.Length;
        }
    }

    /// <summary>Copies samples oldest-to-newest into <paramref name="dst"/>; returns how many.</summary>
    public int CopyTo(float[] dst)
    {
        int n = Math.Min(_count, dst.Length);
        for (int i = 0; i < n; i++)
            dst[i] = _buf[(_start + (_count - n) + i) % _buf.Length];
        return n;
    }

    public readonly record struct Stats(float Min, float Max, float Avg, int Samples);

    public Stats Compute()
    {
        float min = float.PositiveInfinity, max = float.NegativeInfinity, sum = 0;
        int n = 0;
        for (int i = 0; i < _count; i++)
        {
            float v = _buf[(_start + i) % _buf.Length];
            if (float.IsNaN(v)) continue;
            if (v < min) min = v;
            if (v > max) max = v;
            sum += v;
            n++;
        }
        return n == 0 ? default : new Stats(min, max, sum / n, n);
    }
}
