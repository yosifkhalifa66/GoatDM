using System.Diagnostics;

namespace GoatDM;

internal sealed class DownloadRateLimiter
{
    private double _bytesPerSecond;
    private readonly object _sync = new();
    private long _nextAvailableTimestamp;

    public DownloadRateLimiter(int maxMegabytesPerSecond)
    {
        SetLimit(maxMegabytesPerSecond);
    }

    public void SetLimit(int maxMegabytesPerSecond)
    {
        lock (_sync)
            _bytesPerSecond = Math.Max(0, maxMegabytesPerSecond) * 1024d * 1024d;
    }

    public async ValueTask WaitAsync(int bytes, CancellationToken cancellationToken)
    {
        if (bytes <= 0)
            return;

        TimeSpan delay;
        lock (_sync)
        {
            if (_bytesPerSecond <= 0)
                return;
            var now = Stopwatch.GetTimestamp();
            var start = Math.Max(now, _nextAvailableTimestamp);
            _nextAvailableTimestamp = start
                + (long)Math.Ceiling(bytes / _bytesPerSecond * Stopwatch.Frequency);
            delay = TimeSpan.FromSeconds(Math.Max(0, start - now) / (double)Stopwatch.Frequency);
        }

        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, cancellationToken);
    }
}
