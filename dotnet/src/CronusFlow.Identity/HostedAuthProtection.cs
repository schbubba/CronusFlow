using System.Security.Cryptography;
using System.Text;
using CronusFlow.Platform;

namespace CronusFlow.Identity;

/// <summary>
/// Sink for hosted identity audit events. The platform control-plane store is
/// the default implementation so audit records share the mandatory platform
/// audit trail.
/// </summary>
public interface IHostedAuditSink
{
    Task RecordAsync(PlatformAuditEventRecord audit, CancellationToken cancellationToken = default);
}

public sealed class PlatformHostedAuditSink : IHostedAuditSink
{
    private readonly IPlatformOperatorRepository _operators;

    public PlatformHostedAuditSink(IPlatformOperatorRepository operators)
    {
        _operators = operators ?? throw new ArgumentNullException(nameof(operators));
    }

    public Task RecordAsync(PlatformAuditEventRecord audit, CancellationToken cancellationToken = default) =>
        _operators.RecordAuditAsync(audit, cancellationToken);
}

public sealed class HostedAuthProtectionOptions
{
    public int MaxRequestsPerWindow { get; init; } = 30;

    public TimeSpan RequestWindow { get; init; } = TimeSpan.FromMinutes(1);

    public int MaxFailedAttempts { get; init; } = 5;

    public TimeSpan FailureWindow { get; init; } = TimeSpan.FromMinutes(1);

    public TimeSpan LockoutDuration { get; init; } = TimeSpan.FromMinutes(5);

    public int MaxTrackedKeys { get; init; } = 1000;

    public void Validate()
    {
        if (MaxRequestsPerWindow < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxRequestsPerWindow));
        }

        if (RequestWindow <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RequestWindow));
        }

        if (MaxFailedAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFailedAttempts));
        }

        if (FailureWindow <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(FailureWindow));
        }

        if (LockoutDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(LockoutDuration));
        }

        if (MaxTrackedKeys < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTrackedKeys));
        }
    }
}

/// <summary>
/// Bounded hosted auth admission and lockout control. Admission limits protect
/// hosted auth routes from request floods; repeated failed callbacks lock the
/// caller key until the lockout window ends.
/// </summary>
public sealed class HostedAuthRateLimiter
{
    private readonly IPlatformClock _clock;
    private readonly HostedAuthProtectionOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _requests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FailureState> _failures = new(StringComparer.Ordinal);

    public HostedAuthRateLimiter(IPlatformClock clock, HostedAuthProtectionOptions? options = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? new HostedAuthProtectionOptions();
        _options.Validate();
    }

    public bool IsLocked(string plane, string key)
    {
        var bucket = BucketKey(plane, key);
        var now = _clock.UtcNow;
        lock (_gate)
        {
            if (!_failures.TryGetValue(bucket, out var state))
            {
                return false;
            }

            if (state.LockedUntil is not null && state.LockedUntil.Value > now)
            {
                return true;
            }

            if (state.LockedUntil is not null)
            {
                _failures.Remove(bucket);
            }

            return false;
        }
    }

    public int FailureCount(string plane, string key)
    {
        var bucket = BucketKey(plane, key);
        var now = _clock.UtcNow;
        lock (_gate)
        {
            if (!_failures.TryGetValue(bucket, out var state))
            {
                return 0;
            }

            return state.Failures.Count(value => value >= now - _options.FailureWindow);
        }
    }

    public void EnsureAllowed(string plane, string key)
    {
        var bucket = BucketKey(plane, key);
        var now = _clock.UtcNow;
        lock (_gate)
        {
            PruneExpired(now);
            if (_failures.TryGetValue(bucket, out var state))
            {
                if (state.LockedUntil is not null && state.LockedUntil.Value > now)
                {
                    throw RateLimited("Too many failed authentication attempts. Try again later.");
                }

                if (state.LockedUntil is not null)
                {
                    _failures.Remove(bucket);
                }
            }

            if (!_requests.TryGetValue(bucket, out var requests))
            {
                if (_requests.Count >= _options.MaxTrackedKeys)
                {
                    throw RateLimited("Too many authentication clients. Try again later.");
                }

                requests = new Queue<DateTimeOffset>();
                _requests[bucket] = requests;
            }

            var cutoff = now - _options.RequestWindow;
            while (requests.Count > 0 && requests.Peek() <= cutoff)
            {
                requests.Dequeue();
            }

            if (requests.Count >= _options.MaxRequestsPerWindow)
            {
                throw RateLimited("Too many authentication requests. Try again later.");
            }

            requests.Enqueue(now);
        }
    }

    public void RecordFailure(string plane, string key)
    {
        var bucket = BucketKey(plane, key);
        var now = _clock.UtcNow;
        lock (_gate)
        {
            PruneExpired(now);
            if (!_failures.TryGetValue(bucket, out var state))
            {
                if (_failures.Count >= _options.MaxTrackedKeys)
                {
                    return;
                }

                state = new FailureState();
                _failures[bucket] = state;
            }

            if (state.LockedUntil is not null && state.LockedUntil.Value > now)
            {
                return;
            }

            state.Failures.RemoveAll(value => value < now - _options.FailureWindow);
            state.Failures.Add(now);
            if (state.Failures.Count >= _options.MaxFailedAttempts)
            {
                state.Failures.Clear();
                state.LockedUntil = now.Add(_options.LockoutDuration);
            }
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var requestCutoff = now - _options.RequestWindow;
        foreach (var key in _requests.Keys.ToArray())
        {
            var requests = _requests[key];
            while (requests.Count > 0 && requests.Peek() <= requestCutoff)
            {
                requests.Dequeue();
            }

            if (requests.Count == 0)
            {
                _requests.Remove(key);
            }
        }

        var failureCutoff = now - _options.FailureWindow;
        foreach (var key in _failures.Keys.ToArray())
        {
            var state = _failures[key];
            state.Failures.RemoveAll(value => value < failureCutoff);
            if ((state.LockedUntil is null || state.LockedUntil.Value <= now)
                && state.Failures.Count == 0)
            {
                _failures.Remove(key);
            }
        }
    }

    public void RecordSuccess(string plane, string key)
    {
        var bucket = BucketKey(plane, key);
        lock (_gate)
        {
            _failures.Remove(bucket);
        }
    }

    private static string BucketKey(string plane, string key)
    {
        var normalizedPlane = string.IsNullOrWhiteSpace(plane) ? "unknown" : plane.Trim();
        var normalizedKey = string.IsNullOrWhiteSpace(key) ? "anonymous" : key.Trim();
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{normalizedPlane}\n{normalizedKey}")));
        return $"{normalizedPlane}|{hash}";
    }

    private static HostedIdentityException RateLimited(string message) =>
        new(HostedIdentityErrorCodes.RateLimited, 429, message);

    private sealed class FailureState
    {
        public List<DateTimeOffset> Failures { get; } = [];

        public DateTimeOffset? LockedUntil { get; set; }
    }
}

public static class HostedAuditEvents
{
    public static PlatformAuditEventRecord Create(
        DateTimeOffset now,
        PlatformActor actor,
        string action,
        string targetType,
        string targetId,
        string? accountId = null,
        string? organizationId = null,
        string outcome = PlatformAuditOutcomes.Succeeded,
        string? reason = null,
        string? metadataJson = null)
    {
        return PlatformRules.Audit(
            now,
            actor,
            action,
            targetType,
            targetId,
            accountId: SafeId(accountId),
            organizationId: SafeId(organizationId),
            outcome: outcome,
            reason: reason,
            metadataJson: metadataJson);
    }

    public static string? SafeId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        try
        {
            return PlatformRules.RequireId(trimmed, "auditId");
        }
        catch (PlatformValidationException)
        {
            return null;
        }
    }

    public static string SafeTargetId(string? value, string fallback = "hosted_identity")
    {
        return SafeId(value) ?? fallback;
    }
}
