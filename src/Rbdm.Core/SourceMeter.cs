using System.Diagnostics;

namespace Rbdm.Core;

public sealed record SourceStats(string Host, long Bytes, int Connections, int Failures,
    double Seconds, string State);

internal sealed class SourceMeter(string host)
{
    private readonly Lock gate = new();
    private readonly Stopwatch elapsed = new();
    private long bytes;
    private int connections;
    private int failures;
    public string Host { get; set; } = host;
    public string State { get; set; } = "Consultando";

    public void Start()
    {
        lock (gate)
            if (connections++ == 0)
                elapsed.Start();
    }

    public void Stop()
    {
        lock (gate)
            if (--connections == 0)
                elapsed.Stop();
    }

    public void Add(long count) => Interlocked.Add(ref bytes, count);
    public void Fail() => Interlocked.Increment(ref failures);

    public SourceStats Read()
    {
        lock (gate)
            return new(Host, Interlocked.Read(ref bytes), connections, Volatile.Read(ref failures),
                elapsed.Elapsed.TotalSeconds, State);
    }
}
