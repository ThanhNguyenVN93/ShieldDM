using System.Diagnostics;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Thread-safe token-bucket bandwidth limiter shared across all HTTP download segments.
/// Reads AppOptions.SpeedLimitKbPerSec dynamically so changes in Options apply immediately.
/// </summary>
public sealed class BandwidthLimiter
{
    private readonly AppOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private double _availableTokens;
    private long _lastRefillTicks = Stopwatch.GetTimestamp();
    private bool _wasUnlimited = true;

    public BandwidthLimiter(AppOptions options)
    {
        _options = options;
    }

    public async ValueTask ThrottleAsync(int bytesConsumed, CancellationToken ct)
    {
        int limitKb = _options.SpeedLimitKbPerSec;
        if (limitKb <= 0 || bytesConsumed <= 0)
        {
            _wasUnlimited = true;
            return;
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            TimeSpan delayNeeded = TimeSpan.Zero;

            await _gate.WaitAsync(ct);
            try
            {
                limitKb = _options.SpeedLimitKbPerSec;
                if (limitKb <= 0)
                {
                    _wasUnlimited = true;
                    return;
                }

                double rateBytesPerSec = limitKb * 1024.0;
                double maxBurst = Math.Max(rateBytesPerSec, 262_144); // at least 256 KB burst
                long nowTicks = Stopwatch.GetTimestamp();

                if (_wasUnlimited)
                {
                    _wasUnlimited = false;
                    _lastRefillTicks = nowTicks;
                    _availableTokens = Math.Min(_availableTokens, maxBurst);
                }
                else
                {
                    double elapsed = Stopwatch.GetElapsedTime(_lastRefillTicks, nowTicks).TotalSeconds;
                    if (elapsed > 0)
                    {
                        _availableTokens = Math.Min(maxBurst, _availableTokens + elapsed * rateBytesPerSec);
                        _lastRefillTicks = nowTicks;
                    }
                }

                if (_availableTokens >= bytesConsumed)
                {
                    _availableTokens -= bytesConsumed;
                    return;
                }

                double deficit = bytesConsumed - _availableTokens;
                delayNeeded = TimeSpan.FromSeconds(deficit / rateBytesPerSec);
                if (delayNeeded < TimeSpan.FromMilliseconds(10))
                    delayNeeded = TimeSpan.FromMilliseconds(10);
            }
            finally
            {
                _gate.Release();
            }

            await Task.Delay(delayNeeded, ct);
        }
    }
}
