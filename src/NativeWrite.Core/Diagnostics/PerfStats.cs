using System.Diagnostics;

namespace NativeWrite.Core.Diagnostics;

/// <summary>
/// Lightweight rolling performance statistics (frame times, ink latency, save durations).
/// Allocation-free on the hot path; read by the optional on-screen performance overlay and
/// written to the performance log.
/// </summary>
public sealed class RollingStat(int capacity = 240)
{
    private readonly double[] _v = new double[capacity];
    private int _n, _head;
    public void Add(double value) { _v[_head] = value; _head = (_head + 1) % _v.Length; if (_n < _v.Length) _n++; }
    public int Count => _n;
    public double Average { get { if (_n == 0) return 0; double s = 0; for (int i = 0; i < _n; i++) s += _v[i]; return s / _n; } }
    public double Max { get { double m = 0; for (int i = 0; i < _n; i++) m = Math.Max(m, _v[i]); return m; } }
    public double Percentile(double p)
    {
        if (_n == 0) return 0;
        var copy = _v.AsSpan(0, _n).ToArray();
        Array.Sort(copy);
        return copy[Math.Clamp((int)Math.Ceiling(p * _n) - 1, 0, _n - 1)];
    }
}

public static class PerfStats
{
    public static readonly Stopwatch Clock = Stopwatch.StartNew();
    public static readonly RollingStat FrameMs = new();
    public static readonly RollingStat InkLatencyMs = new();
    public static readonly RollingStat SaveMs = new(60);
    public static readonly RollingStat DryRenderMs = new();
    public static double StartupToFirstFrameMs { get; set; }
    public static double StartupToInteractiveMs { get; set; }

    public static string Summary() =>
        $"frame {FrameMs.Average:0.0}ms (p95 {FrameMs.Percentile(0.95):0.0}) | ink {InkLatencyMs.Average:0.0}ms (p95 {InkLatencyMs.Percentile(0.95):0.0}) | " +
        $"dry {DryRenderMs.Average:0.0}ms | save {SaveMs.Average:0}ms | startup {StartupToFirstFrameMs:0}ms";
}
