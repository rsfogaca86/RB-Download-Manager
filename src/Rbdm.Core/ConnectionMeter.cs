using System.Diagnostics;

namespace Rbdm.Core;

public sealed record ConnectionStats(int Number, string Host, long Start, long? Length, long Received,
    long Traffic, double Seconds, string Status, int Parallel = 1)
{
    /// <summary>O servidor não quis esta conexão.</summary>
    public const string Refused = "Recusada";
}

internal sealed class ConnectionMeter(int number)
{
    private readonly Lock gate = new();
    private readonly Stopwatch elapsed = new();
    private ConnectionStats? current;

    public void Start(string host, long start, long? length, int parallel = 1)
    {
        lock (gate)
        {
            current = new(number, host, start, length, 0, current?.Traffic ?? 0, 0, "Conectando", parallel);
            elapsed.Start();
        }
    }

    public void Add(long count)
    {
        lock (gate)
        {
            var row = current!;
            current = row with
            {
                Received = row.Received + count,
                Traffic = row.Traffic + count,
                Status = "Baixando"
            };
        }
    }

    public void Stop(string status)
    {
        lock (gate)
        {
            elapsed.Stop();
            current = current! with { Status = status };
        }
    }

    public ConnectionStats? Read()
    {
        lock (gate)
            return current is null ? null : current with { Seconds = elapsed.Elapsed.TotalSeconds };
    }
}
