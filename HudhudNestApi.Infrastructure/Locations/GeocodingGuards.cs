using Microsoft.Extensions.Options;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>Serializes calls to the provider and keeps the minimum gap the usage policy requires.</summary>
public sealed class GeocodingThrottle : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time;
    private readonly IOptionsMonitor<GeocodingOptions> _options;
    private DateTimeOffset _lastCall = DateTimeOffset.MinValue;

    public GeocodingThrottle(IOptionsMonitor<GeocodingOptions> options, TimeProvider? time = null)
    {
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>Waits for the turn; null when the wait would exceed the allowed queue time. Dispose the result after the call.</summary>
    public async Task<IDisposable?> AcquireAsync(CancellationToken ct)
    {
        var options = _options.CurrentValue;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.MaxQueueWaitMilliseconds);

        try
        {
            await _gate.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }

        var wait = _lastCall + TimeSpan.FromMilliseconds(options.MinIntervalMilliseconds) - _time.GetUtcNow();
        if (wait > TimeSpan.Zero)
        {
            if (wait > TimeSpan.FromMilliseconds(options.MaxQueueWaitMilliseconds))
            {
                _gate.Release();
                return null;
            }

            try { await Task.Delay(wait, _time, ct); }
            catch { _gate.Release(); throw; }
        }

        return new Releaser(this);
    }

    private void Release()
    {
        _lastCall = _time.GetUtcNow();
        _gate.Release();
    }

    private sealed class Releaser(GeocodingThrottle owner) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.Release();
        }
    }
}

/// <summary>Stops calling a failing provider for a while so a provider outage costs one fast refusal, not a timeout per request.</summary>
public sealed class GeocodingCircuitBreaker
{
    private readonly object _lock = new();
    private readonly TimeProvider _time;
    private readonly IOptionsMonitor<GeocodingOptions> _options;
    private int _failures;
    private DateTimeOffset _openUntil = DateTimeOffset.MinValue;
    private bool _halfOpenProbe;

    public GeocodingCircuitBreaker(IOptionsMonitor<GeocodingOptions> options, TimeProvider? time = null)
    {
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public bool IsOpen
    {
        get
        {
            lock (_lock) return _time.GetUtcNow() < _openUntil;
        }
    }

    /// <summary>False while open. After the open period one probe request is let through.</summary>
    public bool TryEnter()
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (now < _openUntil) return false;
            if (_failures >= _options.CurrentValue.CircuitFailureThreshold)
            {
                if (_halfOpenProbe) return false;
                _halfOpenProbe = true;
            }
            return true;
        }
    }

    public void Success()
    {
        lock (_lock) { _failures = 0; _halfOpenProbe = false; _openUntil = DateTimeOffset.MinValue; }
    }

    public void Failure()
    {
        lock (_lock)
        {
            _failures++;
            _halfOpenProbe = false;
            if (_failures >= _options.CurrentValue.CircuitFailureThreshold)
                _openUntil = _time.GetUtcNow().AddSeconds(_options.CurrentValue.CircuitOpenSeconds);
        }
    }
}
