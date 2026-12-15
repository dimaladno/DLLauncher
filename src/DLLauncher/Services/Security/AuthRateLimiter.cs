using System;
using System.Collections.Concurrent;

namespace DLLauncher.Services.Security;

/// <summary>
/// Brute-force & automated credential stuffing protection for login providers.
/// Enforces sliding-window failure tracking with progressive exponential cooldowns.
/// </summary>
public sealed class AuthRateLimiter
{
    private sealed class BucketState
    {
        public int Failures;
        public DateTime WindowStartUtc;
        public DateTime LockedUntilUtc;
    }

    private readonly ConcurrentDictionary<string, BucketState> _buckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _maxFailuresBeforeLock;
    private readonly TimeSpan _window;
    private readonly Func<DateTime> _utcNow;

    public AuthRateLimiter(
        int maxFailuresBeforeLock = 5,
        TimeSpan? window = null,
        Func<DateTime>? utcNow = null)
    {
        _maxFailuresBeforeLock = Math.Max(2, maxFailuresBeforeLock);
        _window = window ?? TimeSpan.FromMinutes(3);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public bool TryCheckAllowed(string key, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(key))
            return true;

        if (!_buckets.TryGetValue(key, out var bucket))
            return true;

        var now = _utcNow();
        lock (bucket)
        {
            if (bucket.LockedUntilUtc > now)
            {
                retryAfter = bucket.LockedUntilUtc - now;
                return false;
            }

            if (now - bucket.WindowStartUtc > _window)
                bucket.Failures = 0;

            return true;
        }
    }

    public TimeSpan RecordFailure(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return TimeSpan.Zero;

        var now = _utcNow();
        var bucket = _buckets.GetOrAdd(key, _ => new BucketState { WindowStartUtc = now });
        lock (bucket)
        {
            if (now - bucket.WindowStartUtc > _window && bucket.LockedUntilUtc <= now)
            {
                bucket.Failures = 0;
                bucket.WindowStartUtc = now;
            }

            bucket.Failures++;
            if (bucket.Failures < _maxFailuresBeforeLock)
                return TimeSpan.Zero;

            var exponent = Math.Min(4, bucket.Failures - _maxFailuresBeforeLock);
            var lockSeconds = 15 * (1 << exponent); // 15s, 30s, 60s, 120s, 240s
            var lockDuration = TimeSpan.FromSeconds(lockSeconds);
            bucket.LockedUntilUtc = now + lockDuration;
            return lockDuration;
        }
    }

    public void RecordSuccess(string key)
    {
        if (!string.IsNullOrWhiteSpace(key))
            _buckets.TryRemove(key, out _);
    }
}