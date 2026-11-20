namespace DormFix.Api.Services;

/// <summary>
/// Applies a short lockout to repeated failed sign-in attempts for a user and client address.
/// </summary>
public sealed class LoginAttemptTracker
{
    private readonly int _maximumFailures;
    private readonly TimeSpan _attemptWindow;
    private readonly TimeSpan _lockoutDuration;
    private readonly object _gate = new();
    private readonly Dictionary<string, AttemptState> _attempts = new(StringComparer.Ordinal);
    private int _operations;

    public LoginAttemptTracker(int maximumFailures = 5, int attemptWindowMinutes = 15, int lockoutMinutes = 15)
    {
        _maximumFailures = Math.Clamp(maximumFailures, 3, 20);
        _attemptWindow = TimeSpan.FromMinutes(Math.Clamp(attemptWindowMinutes, 1, 120));
        _lockoutDuration = TimeSpan.FromMinutes(Math.Clamp(lockoutMinutes, 1, 120));
    }

    public bool TryGetRemainingLockout(string key, out TimeSpan remaining)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            RemoveExpiredEntriesOccasionally(now);

            if (!_attempts.TryGetValue(key, out var state))
            {
                remaining = TimeSpan.Zero;
                return false;
            }

            if (state.LockedUntilUtc is { } lockedUntil && lockedUntil > now)
            {
                remaining = lockedUntil - now;
                return true;
            }

            if (now - state.WindowStartedAtUtc >= _attemptWindow || state.LockedUntilUtc.HasValue)
            {
                _attempts.Remove(key);
            }

            remaining = TimeSpan.Zero;
            return false;
        }
    }

    public void RecordFailure(string key)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            RemoveExpiredEntriesOccasionally(now);

            if (!_attempts.TryGetValue(key, out var state) || now - state.WindowStartedAtUtc >= _attemptWindow)
            {
                state = new AttemptState(now);
                _attempts[key] = state;
            }

            state.FailureCount++;
            state.LastAttemptAtUtc = now;

            if (state.FailureCount >= _maximumFailures)
            {
                state.LockedUntilUtc = now.Add(_lockoutDuration);
            }
        }
    }

    public void RecordSuccess(string key)
    {
        lock (_gate)
        {
            _attempts.Remove(key);
            RemoveExpiredEntriesOccasionally(DateTimeOffset.UtcNow);
        }
    }

    private void RemoveExpiredEntriesOccasionally(DateTimeOffset now)
    {
        _operations++;
        if (_operations % 256 != 0)
        {
            return;
        }

        var cutoff = now - _attemptWindow - _lockoutDuration;
        foreach (var key in _attempts
                     .Where(pair => pair.Value.LastAttemptAtUtc < cutoff)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            _attempts.Remove(key);
        }
    }

    private sealed class AttemptState(DateTimeOffset startedAtUtc)
    {
        public DateTimeOffset WindowStartedAtUtc { get; } = startedAtUtc;
        public DateTimeOffset LastAttemptAtUtc { get; set; } = startedAtUtc;
        public int FailureCount { get; set; }
        public DateTimeOffset? LockedUntilUtc { get; set; }
    }
}
