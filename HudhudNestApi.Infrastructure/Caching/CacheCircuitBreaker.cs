namespace HudhudNestApi.Infrastructure.Caching;

/// <summary>
/// A small circuit for a remote cache that the caller can live without (QA Phase 25, P25-D04).
///
/// With Redis stopped, every authenticated request waited for two StackExchange.Redis timeouts (5 s to read the
/// security-stamp snapshot, 5 s to write it) before falling back to the database: 11 to 12 s per call while public
/// reads were fast. After <see cref="FailureThreshold"/> consecutive failures the circuit opens for
/// <see cref="CooldownPeriod"/>; while open the caller skips the cache and goes straight to its fallback. The first
/// call after the cooldown is the probe: success closes the circuit, failure re-opens it. Each guarded call is also
/// capped at <see cref="OperationTimeout"/> so one slow answer cannot hold a request for seconds.
/// </summary>
public sealed class CacheCircuitBreaker
{
    public const int FailureThreshold = 2;
    public static readonly TimeSpan CooldownPeriod = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan OperationTimeout = TimeSpan.FromMilliseconds(750);

    private readonly TimeProvider _time;
    private readonly TimeSpan _operationTimeout;
    private readonly object _gate = new();
    private int _consecutiveFailures;
    private DateTimeOffset _openUntil = DateTimeOffset.MinValue;

    public CacheCircuitBreaker(TimeProvider? time = null, TimeSpan? operationTimeout = null)
    {
        _time = time ?? TimeProvider.System;
        _operationTimeout = operationTimeout ?? OperationTimeout;
    }

    public bool IsOpen
    {
        get { lock (_gate) return _time.GetUtcNow() < _openUntil; }
    }

    /// <summary>
    /// Runs <paramref name="operation"/> unless the circuit is open. Returns <c>(true, value)</c> on success and
    /// <c>(false, default)</c> when the circuit is open, the call failed or it timed out. A caller that cancelled its
    /// own request is rethrown, not counted as a cache failure.
    /// </summary>
    public async Task<(bool Succeeded, T? Value)> TryAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        Action<Exception>? onFailure,
        CancellationToken cancellationToken)
    {
        if (IsOpen) return (false, default);

        try
        {
            var value = await operation(cancellationToken).WaitAsync(_operationTimeout, _time, cancellationToken);
            lock (_gate)
            {
                _consecutiveFailures = 0;
                _openUntil = DateTimeOffset.MinValue;
            }
            return (true, value);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _consecutiveFailures++;
                if (_consecutiveFailures >= FailureThreshold)
                    _openUntil = _time.GetUtcNow() + CooldownPeriod;
            }
            onFailure?.Invoke(ex);
            return (false, default);
        }
    }
}
