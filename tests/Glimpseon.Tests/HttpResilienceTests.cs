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

// 单元测试
using System.Net;
using System.Net.Http.Headers;
using Glimpseon.Core;
using Xunit;

namespace Glimpseon.Tests;

public class HttpResilienceTests
{
    private static HttpResponseMessage Text(HttpStatusCode status, string body = "ok")
        => new(status) { Content = new StringContent(body) };

    private static Task<T> Run<T>(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        HttpResilienceOptions options,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        List<TimeSpan> delays,
        Func<DateTimeOffset> clock,
        CancellationToken ct = default,
        double sample = 0.5)
    {
        return HttpResilience.ExecuteAsync(
            "https://example.test/api",
            options,
            send,
            read,
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            },
            clock,
            ct,
            () => sample);
    }

    private static Task<string> ReadString(HttpResponseMessage response, CancellationToken token)
        => response.Content.ReadAsStringAsync(token);

    [Fact]
    public async Task Retries_ThenSucceeds_WithExponentialDelays()
    {
        var calls = 0;
        var delays = new List<TimeSpan>();
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var options = new HttpResilienceOptions
        {
            MaxAttempts = 3,
            BaseDelay = TimeSpan.FromMilliseconds(100),
            MaxDelay = TimeSpan.FromSeconds(1),
            Jitter = 0,
            BreakerKey = "test-retry-" + Guid.NewGuid(),
        };

        var result = await Run(
            (_, _) =>
            {
                calls++;
                return Task.FromResult(calls < 3
                    ? Text(HttpStatusCode.ServiceUnavailable)
                    : Text(HttpStatusCode.OK, "done"));
            },
            options,
            ReadString,
            delays,
            () => now);

        Assert.Equal("done", result);
        Assert.Equal(3, calls);
        Assert.Equal([TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)], delays);
    }

    [Fact]
    public async Task Timeout_IsRetried()
    {
        var calls = 0;
        var delays = new List<TimeSpan>();
        var options = new HttpResilienceOptions
        {
            MaxAttempts = 2,
            AttemptTimeout = TimeSpan.FromMilliseconds(30),
            BaseDelay = TimeSpan.FromMilliseconds(5),
            MaxDelay = TimeSpan.FromMilliseconds(10),
            Jitter = 0,
            BreakerKey = "test-timeout-" + Guid.NewGuid(),
        };

        var result = await Run(
            async (_, token) =>
            {
                calls++;
                if (calls == 1)
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                return Text(HttpStatusCode.OK, "late-ok");
            },
            options,
            ReadString,
            delays,
            () => DateTimeOffset.UnixEpoch);

        Assert.Equal("late-ok", result);
        Assert.Equal(2, calls);
        Assert.Single(delays);
    }

    [Fact]
    public async Task ClientError_IsNotRetried()
    {
        var calls = 0;
        var delays = new List<TimeSpan>();
        var options = new HttpResilienceOptions
        {
            MaxAttempts = 3,
            BreakerKey = "test-404-" + Guid.NewGuid(),
        };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Run(
            (_, _) =>
            {
                calls++;
                return Task.FromResult(Text(HttpStatusCode.NotFound));
            },
            options,
            ReadString,
            delays,
            () => DateTimeOffset.UnixEpoch));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal(1, calls);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task RateLimit_HonorsRetryAfter()
    {
        var calls = 0;
        var delays = new List<TimeSpan>();
        var options = new HttpResilienceOptions
        {
            MaxAttempts = 2,
            MaxDelay = TimeSpan.FromSeconds(5),
            Jitter = 0,
            BreakerKey = "test-429-" + Guid.NewGuid(),
        };

        var result = await Run(
            (_, _) =>
            {
                calls++;
                if (calls == 1)
                {
                    var limited = Text(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                    return Task.FromResult(limited);
                }
                return Task.FromResult(Text(HttpStatusCode.OK, "recovered"));
            },
            options,
            ReadString,
            delays,
            () => DateTimeOffset.UnixEpoch);

        Assert.Equal("recovered", result);
        Assert.Equal([TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task CallerCancellation_Propagates()
    {
        var calls = 0;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var options = new HttpResilienceOptions { MaxAttempts = 3, BreakerKey = "test-cancel-" + Guid.NewGuid() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(
            (_, token) =>
            {
                calls++;
                token.ThrowIfCancellationRequested();
                return Task.FromResult(Text(HttpStatusCode.OK));
            },
            options,
            ReadString,
            [],
            () => DateTimeOffset.UnixEpoch,
            cts.Token));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Breaker_Opens_FailsFast_AndRecovers()
    {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var calls = 0;
        var delays = new List<TimeSpan>();
        var options = new HttpResilienceOptions
        {
            MaxAttempts = 2,
            BreakerThreshold = 2,
            BreakerOpenDuration = TimeSpan.FromSeconds(30),
            BreakerKey = "test-breaker-" + Guid.NewGuid(),
        };
        Task<HttpResponseMessage> Fail(HttpRequestMessage _, CancellationToken __)
        {
            calls++;
            return Task.FromResult(Text(HttpStatusCode.BadGateway));
        }

        await Assert.ThrowsAsync<HttpRequestException>(() => Run(Fail, options, ReadString, delays, () => now));
        Assert.Equal(2, calls);
        Assert.Equal(CircuitState.Open, HttpResilience.GetBreaker(options.BreakerKey!, options).State);

        // 熔断中 不发起请求
        var open = await Assert.ThrowsAsync<CircuitOpenException>(() => Run(Fail, options, ReadString, delays, () => now));
        Assert.Equal(2, calls);
        Assert.True(open.RetryAfter > TimeSpan.Zero);

        // 到期后半开探针成功 恢复闭合
        now = now.AddSeconds(31);
        var result = await Run(
            (_, _) =>
            {
                calls++;
                return Task.FromResult(Text(HttpStatusCode.OK, "back"));
            },
            options,
            ReadString,
            delays,
            () => now);
        Assert.Equal("back", result);
        Assert.Equal(3, calls);
        Assert.Equal(CircuitState.Closed, HttpResilience.GetBreaker(options.BreakerKey!, options).State);
    }

    [Fact]
    public void CircuitBreaker_HalfOpen_FailureReopens_AndAbandonReleasesProbe()
    {
        var t0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var breaker = new CircuitBreaker("svc", failureThreshold: 2, openDuration: TimeSpan.FromSeconds(10));

        Assert.True(breaker.TryAcquire(t0));
        breaker.RecordFailure(t0);
        Assert.Equal(CircuitState.Closed, breaker.State);
        breaker.RecordFailure(t0);
        Assert.Equal(CircuitState.Open, breaker.State);
        Assert.False(breaker.TryAcquire(t0.AddSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(5), breaker.RemainingOpen(t0.AddSeconds(5)));

        // 半开仅放行一个探针
        Assert.True(breaker.TryAcquire(t0.AddSeconds(10)));
        Assert.Equal(CircuitState.HalfOpen, breaker.State);
        Assert.False(breaker.TryAcquire(t0.AddSeconds(10)));
        breaker.RecordFailure(t0.AddSeconds(10));
        Assert.Equal(CircuitState.Open, breaker.State);
        Assert.False(breaker.TryAcquire(t0.AddSeconds(15)));

        // 取消探针不消耗名额
        Assert.True(breaker.TryAcquire(t0.AddSeconds(20)));
        breaker.Abandon();
        Assert.True(breaker.TryAcquire(t0.AddSeconds(20)));
        breaker.RecordSuccess(t0.AddSeconds(20));
        Assert.Equal(CircuitState.Closed, breaker.State);
        Assert.True(breaker.TryAcquire(t0));
    }

    [Fact]
    public void RetryBackoff_ExponentialCappedAndJittered()
    {
        var baseDelay = TimeSpan.FromMilliseconds(100);
        var max = TimeSpan.FromMilliseconds(500);

        Assert.Equal(TimeSpan.FromMilliseconds(100), RetryBackoff.Delay(0, baseDelay, max, 0, 0.5));
        Assert.Equal(TimeSpan.FromMilliseconds(200), RetryBackoff.Delay(1, baseDelay, max, 0, 0.5));
        Assert.Equal(TimeSpan.FromMilliseconds(400), RetryBackoff.Delay(2, baseDelay, max, 0, 0.5));
        Assert.Equal(TimeSpan.FromMilliseconds(500), RetryBackoff.Delay(3, baseDelay, max, 0, 0.5));
        Assert.Equal(TimeSpan.FromMilliseconds(500), RetryBackoff.Delay(99, baseDelay, max, 0, 0.5));

        // 抖动边界 1±j
        Assert.Equal(TimeSpan.FromMilliseconds(80), RetryBackoff.Delay(0, baseDelay, max, 0.2, 0));
        Assert.Equal(TimeSpan.FromMilliseconds(120), RetryBackoff.Delay(0, baseDelay, max, 0.2, 1));
        Assert.Equal(TimeSpan.FromMilliseconds(100), RetryBackoff.Delay(0, baseDelay, max, 0.2, 0.5));

        // 负尝试号按 0 处理 样本越界钳制
        Assert.Equal(TimeSpan.FromMilliseconds(120), RetryBackoff.Delay(-5, baseDelay, max, 0.2, 9));
    }
}
