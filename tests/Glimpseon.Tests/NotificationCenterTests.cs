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
using Glimpseon.Core;
using Xunit;

namespace Glimpseon.Tests;

[Collection("NotificationCenter")]
public class NotificationCenterTests
{
    private sealed class RecordingConsumer : INotificationConsumer
    {
        public List<NotificationRequest> Consumed { get; } = [];
        public List<string> Dismissed { get; } = [];
        public bool AutoFinish { get; set; }

        public bool CanConsume(NotificationRequest request) => request.Source.StartsWith("test-", StringComparison.Ordinal);

        public void Consume(NotificationRequest request, Action onFinished)
        {
            Consumed.Add(request);
            if (AutoFinish)
            {
                onFinished();
            }
        }

        public void Update(NotificationRequest request) { }

        public void Dismiss(string id) => Dismissed.Add(id);
    }

    private static NotificationRequest Req(string source, string content, NotificationPriority priority = NotificationPriority.Normal)
        => new()
        {
            Source = source,
            Title = content,
            Content = content,
            Type = NotifType.Corner,
            Priority = priority,
            Duration = 1,
        };

    private static NotificationRecord? LatestRecord(string source)
    {
        var history = NotificationCenter.Instance.History(0, 50);
        return history.FirstOrDefault(r => r.Source == source);
    }

    [Fact]
    public void Submit_EmptyContent_IsDropped()
    {
        var id = NotificationCenter.Instance.Submit(new NotificationRequest { Source = "test-empty", Type = NotifType.Corner });
        Assert.Equal("", id);
    }

    [Fact]
    public void Submit_DedupesWithinTtl_ButEmergencyBypasses()
    {
        var source = "test-dedupe-" + Guid.NewGuid().ToString("N");
        var first = NotificationCenter.Instance.Submit(Req(source, "同一条消息"));
        var second = NotificationCenter.Instance.Submit(Req(source, "同一条消息"));

        Assert.NotEqual("", first);
        Assert.Equal("", second);
        Assert.Equal("deduped", LatestRecord(source)!.State);

        var emergency = NotificationCenter.Instance.Submit(Req(source, "同一条消息", NotificationPriority.Emergency));
        Assert.NotEqual("", emergency);

        // 自定义去重键 不同内容同样拦截
        var key = "dedupe-" + Guid.NewGuid().ToString("N");
        var a = NotificationCenter.Instance.Submit(Req(source, "内容A") with { DedupeKey = key });
        var b = NotificationCenter.Instance.Submit(Req(source, "内容B") with { DedupeKey = key });
        Assert.NotEqual("", a);
        Assert.Equal("", b);
    }

    [Fact]
    public void Submit_RateLimitsPerSource_IgnoringEmergency()
    {
        var original = Config.NotificationSourceRateLimit.Value;
        try
        {
            Config.NotificationSourceRateLimit.Value = 2;
            var source = "test-rate-" + Guid.NewGuid().ToString("N");

            Assert.NotEqual("", NotificationCenter.Instance.Submit(Req(source, "一")));
            Assert.NotEqual("", NotificationCenter.Instance.Submit(Req(source, "二")));
            Assert.Equal("", NotificationCenter.Instance.Submit(Req(source, "三")));
            Assert.Equal("throttled", LatestRecord(source)!.State);

            // 紧急通知不受限流
            Assert.NotEqual("", NotificationCenter.Instance.Submit(Req(source, "四", NotificationPriority.Emergency)));
            // 其他来源不受影响
            var other = "test-rate-other-" + Guid.NewGuid().ToString("N");
            Assert.NotEqual("", NotificationCenter.Instance.Submit(Req(other, "一")));
        }
        finally
        {
            Config.NotificationSourceRateLimit.Value = original;
        }
    }

    [Fact]
    public void Submit_ExpiredRequest_Dropped()
    {
        var source = "test-expired-" + Guid.NewGuid().ToString("N");
        var id = NotificationCenter.Instance.Submit(Req(source, "过期") with { ExpiresAt = DateTime.Now.AddMinutes(-1) });
        Assert.Equal("", id);
        Assert.Equal("expired", LatestRecord(source)!.State);
    }

    [Fact]
    public void History_NewestFirst_WithSkipTake()
    {
        var source = "test-history-" + Guid.NewGuid().ToString("N");
        for (var i = 0; i < 5; i++)
        {
            NotificationCenter.Instance.Submit(Req(source, $"历史{i}"));
        }
        var all = NotificationCenter.Instance.History(0, 500).Where(r => r.Source == source).ToList();
        Assert.True(all.Count >= 5);
        Assert.Equal("历史4", all.First(r => r.Content.StartsWith("历史")).Content);

        var skipped = NotificationCenter.Instance.History(0, 500).Skip(2).Take(1).ToList();
        Assert.Single(skipped);
        Assert.True(skipped[0].CreatedAt <= all[2].CreatedAt);
    }

    [Fact]
    public void Cancel_LiveRequest_DismissesConsumerAndRecordsReason()
    {
        var consumer = new RecordingConsumer { AutoFinish = false };
        NotificationCenter.Instance.Subscribe(consumer, 100);
        try
        {
            var source = "test-cancel-" + Guid.NewGuid().ToString("N");
            var id = NotificationCenter.Instance.Submit(Req(source, "取消我"));
            Assert.NotEqual("", id);

            var canceled = NotificationCenter.Instance.Cancel(id, "测试取消");
            Assert.True(canceled);
            Assert.Contains(id, consumer.Dismissed);
            var record = NotificationCenter.Instance.History(0, 500).FirstOrDefault(r => r.Id == id && r.State == "cancelled");
            Assert.NotNull(record);
            Assert.Equal("测试取消", record!.Reason);
        }
        finally
        {
            NotificationCenter.Instance.Unsubscribe(consumer);
        }
    }

    [Fact]
    public void Subscribe_ConsumerReceivesOrIsIgnoredByPriority()
    {
        var consumer = new RecordingConsumer { AutoFinish = true };
        NotificationCenter.Instance.Subscribe(consumer, 100);
        try
        {
            var source = "test-consume-" + Guid.NewGuid().ToString("N");
            NotificationCenter.Instance.Submit(Req(source, "消费我"));
            Assert.Contains(consumer.Consumed, r => r.Source == source);
        }
        finally
        {
            NotificationCenter.Instance.Unsubscribe(consumer);
        }
    }
}
