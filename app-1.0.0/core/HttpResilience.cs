// Glimpseon
// Copyright (C) 2026 HelloGaoo
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

// HTTP 弹性层
using System.Collections.Concurrent;
using System.Net;

namespace Glimpseon.Core;

public enum CircuitState
{
    Closed,
    Open,
    HalfOpen,
}

public sealed class CircuitOpenException : HttpRequestException
{
    public string BreakerKey { get; }
    public TimeSpan RetryAfter { get; }

    public CircuitOpenException(string key, TimeSpan retryAfter)
        : base($"circuit open: {key}")
    {
        BreakerKey = key;
        RetryAfter = retryAfter;
    }
}

public sealed class CircuitBreaker
{
    private readonly object _gate = new();
    private readonly int _threshold;
    private readonly TimeSpan _openDuration;
    private int _failures;
    private long _openUntilTicks;
    private bool _probing;
    private CircuitState _state = CircuitState.Closed;

    public string Key { get; }

    public CircuitBreaker(string key, int failureThreshold, TimeSpan openDuration)
    {
        Key = key;
        _threshold = Math.Max(1, failureThreshold);
        _openDuration = openDuration > TimeSpan.Zero ? openDuration : TimeSpan.FromSeconds(30);
    }

    public CircuitState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public bool TryAcquire(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_state == CircuitState.Closed)
            {
                return true;
            }
            if (_state == CircuitState.Open)
            {
                if (now.UtcTicks < _openUntilTicks)
                {
                    return false;
                }
                _state = CircuitState.HalfOpen;
                _probing = true;
                return true;
            }
            if (_probing)
            {
                return false;
            }
            _probing = true;
            return true;
        }
    }

    public void RecordSuccess(DateTimeOffset now)
    {
        lock (_gate)
        {
            _failures = 0;
            _probing = false;
            _state = CircuitState.Closed;
        }
    }

    public void RecordFailure(DateTimeOffset now)
    {
        lock (_gate)
        {
            _probing = false;
            if (_state == CircuitState.HalfOpen)
            {
                Open(now);
                return;
            }
            _failures++;
            if (_failures >= _threshold)
            {
                Open(now);
            }
        }
    }

    // 探针取消 释放名额
    public void Abandon()
    {
        lock (_gate)
        {
            _probing = false;
        }
    }

    public TimeSpan RemainingOpen(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_state != CircuitState.Open)
            {
                return TimeSpan.Zero;
            }
            var remaining = _openUntilTicks - now.UtcTicks;
            return remaining > 0 ? TimeSpan.FromTicks(remaining) : TimeSpan.Zero;
        }
    }

    private void Open(DateTimeOffset now)
    {
        _state = CircuitState.Open;
        _openUntilTicks = now.UtcTicks + _openDuration.Ticks;
    }
}

public static class RetryBackoff
{
    // 指数退避加抖动 sample∈[0,1]
    public static TimeSpan Delay(int attempt, TimeSpan baseDelay, TimeSpan maxDelay, double jitter, double sample)
    {
        var exponent = Math.Clamp(attempt, 0, 30);
        var ms = baseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        ms = Math.Min(ms, maxDelay.TotalMilliseconds);
        var j = Math.Clamp(jitter, 0, 1);
        var factor = 1 - j + 2 * j * Math.Clamp(sample, 0, 1);
        return TimeSpan.FromMilliseconds(Math.Max(0, ms * factor));
    }
}

public sealed class HttpResilienceOptions
{
    public int MaxAttempts { get; init; } = 2;
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(8);
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(4);
    public double Jitter { get; init; } = 0.25;
    public bool UseBreaker { get; init; } = true;
    public int BreakerThreshold { get; init; } = 3;
    public TimeSpan BreakerOpenDuration { get; init; } = TimeSpan.FromSeconds(60);
    public string? BreakerKey { get; init; }
}

public static class HttpResilience
{
    internal static readonly HttpResilienceOptions Defaults = new();

    private static readonly ConcurrentDictionary<string, CircuitBreaker> Breakers =
        new(StringComparer.OrdinalIgnoreCase);

    public static async Task<string> GetStringAsync(string url, HttpResilienceOptions? options = null, CancellationToken ct = default)
    {
        return await ExecuteAsync(
            url,
            options ?? Defaults,
            AppUtils.Http.SendAsync,
            static (resp, token) => resp.Content.ReadAsStringAsync(token),
            Task.Delay,
            static () => DateTimeOffset.UtcNow,
            ct,
            static () => Random.Shared.NextDouble()).ConfigureAwait(false);
    }

    public static async Task<byte[]> GetByteArrayAsync(string url, HttpResilienceOptions? options = null, CancellationToken ct = default)
    {
        return await ExecuteAsync(
            url,
            options ?? Defaults,
            AppUtils.Http.SendAsync,
            static (resp, token) => resp.Content.ReadAsByteArrayAsync(token),
            Task.Delay,
            static () => DateTimeOffset.UtcNow,
            ct,
            static () => Random.Shared.NextDouble()).ConfigureAwait(false);
    }

    internal static async Task<T> ExecuteAsync<T>(
        string url,
        HttpResilienceOptions options,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        Func<TimeSpan, CancellationToken, Task> delay,
        Func<DateTimeOffset> clock,
        CancellationToken ct,
        Func<double>? sample = null)
    {
        var key = ResolveKey(url, options);
        var breaker = options.UseBreaker ? ResolveBreaker(key, options) : null;
        var attempts = Math.Max(1, options.MaxAttempts);
        Exception? last = null;

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var now = clock();
            if (breaker is not null && !breaker.TryAcquire(now))
            {
                throw new CircuitOpenException(key, breaker.RemainingOpen(now));
            }

            var wasHalfOpen = breaker?.State == CircuitState.HalfOpen;
            var retryable = false;
            TimeSpan? serverHint = null;
            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (options.AttemptTimeout > TimeSpan.Zero)
                {
                    attemptCts.CancelAfter(options.AttemptTimeout);
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await send(request, attemptCts.Token).ConfigureAwait(false);
                if (IsTransientStatus(response.StatusCode))
                {
                    retryable = true;
                    serverHint = response.Headers.RetryAfter?.Delta;
                    last = new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                    var result = await read(response, attemptCts.Token).ConfigureAwait(false);
                    breaker?.RecordSuccess(clock());
                    if (wasHalfOpen)
                    {
                        Log.Info($"[HTTP] {key} 恢复");
                    }
                    return result;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                breaker?.Abandon();
                throw;
            }
            catch (OperationCanceledException e)
            {
                retryable = true;
                last = new TimeoutException($"请求超时 {options.AttemptTimeout.TotalSeconds:0.#}s", e);
            }
            catch (HttpRequestException e)
            {
                retryable = e.StatusCode is null || IsTransientStatus(e.StatusCode.Value);
                last = e;
            }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException)
            {
                retryable = true;
                last = e;
            }

            if (last is null)
            {
                last = new HttpRequestException("request failed");
            }

            var opened = false;
            if (breaker is not null)
            {
                var before = breaker.State;
                breaker.RecordFailure(clock());
                opened = before != CircuitState.Open && breaker.State == CircuitState.Open;
                if (opened)
                {
                    Log.Warning($"[HTTP] {key} 熔断 {options.BreakerOpenDuration.TotalSeconds:0}s");
                }
            }

            if (!retryable)
            {
                throw last;
            }

            Log.Debug($"[HTTP] {key} 第{attempt + 1}次失败: {last.Message}");
            if (attempt >= attempts - 1 || opened)
            {
                break;
            }

            var step = attempt;
            var wait = serverHint is { } hint && hint > TimeSpan.Zero
                ? (hint > options.MaxDelay ? options.MaxDelay : hint)
                : RetryBackoff.Delay(step, options.BaseDelay, options.MaxDelay, options.Jitter, (sample ?? (static () => Random.Shared.NextDouble()))());
            await delay(wait, ct).ConfigureAwait(false);
        }

        throw last ?? new HttpRequestException("request failed");
    }

    internal static CircuitBreaker GetBreaker(string key, HttpResilienceOptions options)
    {
        return Breakers.GetOrAdd(key, static (k, o) => new CircuitBreaker(k, o.BreakerThreshold, o.BreakerOpenDuration), options);
    }

    internal static void ResetBreakers() => Breakers.Clear();

    private static CircuitBreaker ResolveBreaker(string key, HttpResilienceOptions options) => GetBreaker(key, options);

    private static string ResolveKey(string url, HttpResilienceOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.BreakerKey))
        {
            return options.BreakerKey;
        }
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
        {
            return uri.Host;
        }
        return url;
    }

    private static bool IsTransientStatus(HttpStatusCode status)
    {
        var code = (int)status;
        return code == 408 || code == 429 || code >= 500;
    }
}
