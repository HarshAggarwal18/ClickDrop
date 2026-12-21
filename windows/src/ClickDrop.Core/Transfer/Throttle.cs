using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ClickDrop.Core.Transfer;

/// <summary>
/// Caps how fast all transfers together move bytes (sending and receiving), for example while a game is running.
/// A token bucket with one second of burst; a limit of 0 or less means no limit and costs nothing.
/// </summary>
public sealed class Throttle
{
    private readonly object _lock = new();
    private double _tokens;
    private long _last = Stopwatch.GetTimestamp();

    /// <summary>Bytes per second for every transfer together; 0 = no limit.</summary>
    public long BytesPerSecond { get; set; }

    public ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        long limit = BytesPerSecond;
        if (limit <= 0) return ValueTask.CompletedTask;
        double wait;
        lock (_lock)
        {
            long now = Stopwatch.GetTimestamp();
            _tokens = Math.Min(limit, _tokens + (now - _last) / (double)Stopwatch.Frequency * limit);
            _last = now;
            _tokens -= bytes;
            wait = _tokens < 0 ? -_tokens / limit : 0;
        }
        return wait <= 0 ? ValueTask.CompletedTask : new ValueTask(Task.Delay(TimeSpan.FromSeconds(wait), ct));
    }
}
