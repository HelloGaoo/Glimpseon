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

// 通知中心
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;

namespace Glimpseon.Core;

// 队列快照
public sealed class NotificationSnapshot
{
    public IReadOnlyList<NotificationRecord> Active { get; init; } = [];
    public IReadOnlyList<NotificationRecord> Pending { get; init; } = [];
    public IReadOnlyList<NotificationRecord> Recent { get; init; } = [];
}

// 历史
public sealed class NotificationRecord
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = "system";
    public string Channel { get; set; } = "default";
    public NotificationPriority Priority { get; set; } = NotificationPriority.Normal;
    public NotificationSeverity Severity { get; set; } = NotificationSeverity.Info;
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string Type { get; set; } = NotifType.Corner;
    public string State { get; set; } = "queued";
    public string Reason { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? ShownAt { get; set; }
    public DateTime? AckedAt { get; set; }
    public bool Read { get; set; }
}

// 渲染消费者
public interface INotificationConsumer
{
    bool CanConsume(NotificationRequest request);
    void Consume(NotificationRequest request, Action onFinished);
    void Update(NotificationRequest request);
    void Dismiss(string id);
}

/// <summary>通知中心</summary>
public sealed class NotificationCenter
{
    public static NotificationCenter Instance { get; } = new();

    private static readonly TimeSpan DedupeTtl = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    private readonly List<NotificationRequest> _pending = [];
    private readonly List<(INotificationConsumer Consumer, int Priority)> _consumers = [];
    private readonly List<NotificationRecord> _history = [];
    private readonly Dictionary<string, DateTime> _dedupe = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<DateTime>> _rate = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NotificationRequest> _live = new(StringComparer.Ordinal);

    private long _seq;
    private int _active;
    private int _savePending;

    /// <summary>窗口关闭</summary>
    public event Action<string>? Finished;

    private static string HistoryPath => Path.Combine(Paths.DataUser, "notifications.json");

    private NotificationCenter()
    {
        _consumers.Add((new LegacyNotificationConsumer(), 0));
        LoadHistory();
    }

    /// <summary>提交</summary>
    public string Submit(NotificationRequest request)
    {
        var req = Normalize(request);
        if (string.IsNullOrWhiteSpace(req.Content) && string.IsNullOrWhiteSpace(req.Slots?.Headline))
        {
            Log.Warning("[通知中心] 内容为空 已丢弃");
            return "";
        }

        lock (_gate)
        {
            var now = DateTime.Now;
            if (req.ExpiresAt is { } exp && exp <= now)
            {
                RecordLocked(req, "expired", "提交时已过期");
                ScheduleSave();
                return "";
            }
            if (IsDuplicateLocked(req, now, out var dedupeReason))
            {
                RecordLocked(req, "deduped", dedupeReason);
                ScheduleSave();
                return "";
            }
            if (IsRateLimitedLocked(req, now))
            {
                RecordLocked(req, "throttled", "来源限流");
                ScheduleSave();
                return "";
            }

            _seq++;
            req = req with { Order = _seq };
            _pending.Add(req);
            _pending.Sort(ComparePending);
            RecordLocked(req, "queued", "");
        }

        ScheduleSave();
        Pump();
        // 公告板同步
        if (Config.NotificationSyncBoard.Value)
        {
            Announcements.Append(req.Content);
        }
        return req.Id;
    }

    /// <summary>就地刷新</summary>
    public bool Update(string id, NotificationRequest patch)
    {
        NotificationRequest? updated = null;
        INotificationConsumer? consumer = null;
        lock (_gate)
        {
            var index = _pending.FindIndex(r => r.Id == id);
            if (index >= 0)
            {
                _pending[index] = Merge(_pending[index], patch);
                _pending.Sort(ComparePending);
                return true;
            }
            if (_live.TryGetValue(id, out var live))
            {
                updated = Merge(live, patch);
                _live[id] = updated;
                consumer = PickConsumerLocked(updated);
            }
        }
        if (updated is null)
        {
            return false;
        }
        if (Dispatcher.UIThread.CheckAccess())
        {
            consumer?.Update(updated);
        }
        else
        {
            Dispatcher.UIThread.Post(() => consumer?.Update(updated));
        }
        return true;
    }

    public bool Cancel(string id, string reason = "已取消")
    {
        INotificationConsumer? consumer = null;
        NotificationRequest? req = null;
        lock (_gate)
        {
            var index = _pending.FindIndex(r => r.Id == id);
            if (index >= 0)
            {
                req = _pending[index];
                _pending.RemoveAt(index);
            }
            else if (_live.TryGetValue(id, out var live))
            {
                req = live;
                consumer = PickConsumerLocked(live);
            }
            if (req is null)
            {
                return false;
            }
            RecordLocked(req, "cancelled", reason);
        }
        ScheduleSave();
        consumer?.Dismiss(id);
        NotifyFinished(id);
        return true;
    }

    public IReadOnlyList<NotificationRecord> History(int skip, int take)
    {
        lock (_gate)
        {
            return _history
                .OrderByDescending(r => r.CreatedAt)
                .Skip(Math.Max(0, skip))
                .Take(Math.Clamp(take, 1, 500))
                .ToArray();
        }
    }

    /// <summary>状态快照</summary>
    public NotificationSnapshot Snapshot(string source, int take) => SnapshotCore(source, take);

    /// <summary>状态快照</summary>
    public NotificationSnapshot SnapshotAll(int take) => SnapshotCore(null, take);

    private NotificationSnapshot SnapshotCore(string? source, int take)
    {
        lock (_gate)
        {
            NotificationRecord? RecordOf(NotificationRequest request) => FindRecordLocked(request.Id);
            bool Match(string value) => source is null || value == source;

            var active = _live.Values
                .Where(r => Match(r.Source))
                .OrderByDescending(r => r.CreatedAt)
                .Select(RecordOf)
                .OfType<NotificationRecord>()
                .ToArray();
            var pending = _pending
                .Where(r => Match(r.Source))
                .Select(RecordOf)
                .OfType<NotificationRecord>()
                .ToArray();
            var activeIds = active.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            var pendingIds = pending.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            var recent = _history
                .Where(r => Match(r.Source) && !activeIds.Contains(r.Id) && !pendingIds.Contains(r.Id))
                .OrderByDescending(r => r.CreatedAt)
                .Take(Math.Clamp(take, 1, 200))
                .ToArray();
            return new NotificationSnapshot { Active = active, Pending = pending, Recent = recent };
        }
    }

    public void Subscribe(INotificationConsumer consumer, int priority)
    {
        lock (_gate)
        {
            _consumers.RemoveAll(c => ReferenceEquals(c.Consumer, consumer));
            _consumers.Add((consumer, priority));
        }
    }

    public void Unsubscribe(INotificationConsumer consumer)
    {
        lock (_gate)
        {
            _consumers.RemoveAll(c => ReferenceEquals(c.Consumer, consumer));
        }
    }

    /// <summary>调度</summary>
    public void Pump()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Pump);
            return;
        }

        PruneLive();

        while (true)
        {
            NotificationRequest next;
            INotificationConsumer consumer;
            lock (_gate)
            {
                if (_active >= Math.Max(1, Config.NotificationMaxActive.Value))
                {
                    break;
                }
                var now = DateTime.Now;
                _pending.RemoveAll(r => r.ExpiresAt is { } e && e <= now);
                if (_pending.Count == 0)
                {
                    break;
                }
                next = _pending[0];
                _pending.RemoveAt(0);
                var picked = PickConsumerLocked(next);
                if (picked is null)
                {
                    RecordLocked(next, "failed", "无可用消费者");
                    continue;
                }
                consumer = picked;
                _active++;
                _live[next.Id] = next;
                var record = FindRecordLocked(next.Id);
                if (record is not null)
                {
                    record.State = "shown";
                    record.ShownAt = now;
                }
            }

            ScheduleSave();
            try
            {
                var id = next.Id;
                consumer.Consume(next, () => Finish(id));
            }
            catch (Exception e)
            {
                Log.Error($"[通知中心] 渲染失败 {next.Id}: {e.Message}");
                lock (_gate)
                {
                    _live.Remove(next.Id);
                    _active = Math.Max(0, _active - 1);
                    RecordLocked(next, "failed", e.Message);
                }
                ScheduleSave();
            }
        }
    }

    private void NotifyFinished(string id)
    {
        try
        {
            Finished?.Invoke(id);
        }
        catch (Exception e)
        {
            Log.Warning($"[通知中心] 关闭回调失败: {e.Message}");
        }
    }

    private void Finish(string id)
    {
        lock (_gate)
        {
            if (!_live.Remove(id))
            {
                return;
            }
            var record = FindRecordLocked(id);
            if (record is not null && record.State == "shown")
            {
                record.State = "closed";
            }
            _active = Math.Max(0, _active - 1);
        }
        ScheduleSave();
        NotifyFinished(id);
        Dispatcher.UIThread.Post(Pump);
    }

    /// <summary>确认</summary>
    public void MarkAcked(string id)
    {
        lock (_gate)
        {
            var record = FindRecordLocked(id);
            if (record is null)
            {
                return;
            }
            record.State = "acked";
            record.AckedAt = DateTime.Now;
            record.Read = true;
        }
        ScheduleSave();
    }

    /// <summary>超时关闭</summary>
    public void MarkUnread(string id)
    {
        lock (_gate)
        {
            var record = FindRecordLocked(id);
            if (record is null)
            {
                return;
            }
            record.State = "expired";
            record.Read = false;
        }
        ScheduleSave();
    }

    /// <summary>活跃超时</summary>
    private void PruneLive()
    {
        List<(string Id, INotificationConsumer Consumer)> stale = [];
        lock (_gate)
        {
            var now = DateTime.Now;
            foreach (var pair in _live.ToArray())
            {
                var request = pair.Value;
                var limit = request.RequireAck ? 300 : Math.Max(30, request.Duration + 10);
                var record = FindRecordLocked(pair.Key);
                // 按显示时刻计时
                var shownAt = record?.ShownAt ?? request.CreatedAt;
                if ((now - (shownAt == default ? now : shownAt)).TotalSeconds < limit)
                {
                    continue;
                }
                _live.Remove(pair.Key);
                _active = Math.Max(0, _active - 1);
                if (record is not null)
                {
                    record.State = "expired";
                    record.Read = false;
                }
                var consumer = PickConsumerLocked(request);
                if (consumer is not null)
                {
                    stale.Add((pair.Key, consumer));
                }
            }
        }
        foreach (var (id, consumer) in stale)
        {
            consumer.Dismiss(id);
            NotifyFinished(id);
        }
    }

    private INotificationConsumer? PickConsumerLocked(NotificationRequest request)
    {
        foreach (var entry in _consumers.OrderByDescending(c => c.Priority))
        {
            if (entry.Consumer.CanConsume(request))
            {
                return entry.Consumer;
            }
        }
        return null;
    }

    private static int ComparePending(NotificationRequest a, NotificationRequest b)
    {
        var byPriority = b.Priority.CompareTo(a.Priority);
        if (byPriority != 0)
        {
            return byPriority;
        }
        var byTime = a.CreatedAt.CompareTo(b.CreatedAt);
        return byTime != 0 ? byTime : a.Order.CompareTo(b.Order);
    }

    private static NotificationRequest Normalize(NotificationRequest request)
    {
        var id = string.IsNullOrWhiteSpace(request.Id) ? Guid.NewGuid().ToString("N") : request.Id.Trim();
        var source = string.IsNullOrWhiteSpace(request.Source) ? "system" : request.Source.Trim();
        var channel = string.IsNullOrWhiteSpace(request.Channel) ? "default" : request.Channel.Trim();
        // 标题兜底
        var content = string.IsNullOrWhiteSpace(request.Content)
            ? request.Slots?.Headline ?? ""
            : request.Content;
        return request with
        {
            Id = id,
            Source = source,
            Channel = channel,
            Type = string.IsNullOrWhiteSpace(request.Type) ? NotifType.Corner : request.Type,
            Content = content,
            Title = string.IsNullOrWhiteSpace(request.Title) ? request.Slots?.Headline ?? "" : request.Title,
            Image = (request.Image ?? "").Trim(),
            Buttons = request.Buttons is { Count: > 0 } ? request.Buttons.ToList() : [],
            CreatedAt = request.CreatedAt == default ? DateTime.Now : request.CreatedAt,
        };
    }

    private static NotificationRequest Merge(NotificationRequest current, NotificationRequest patch)
    {
        var slots = current.Slots;
        if (patch.Slots is { } incoming)
        {
            // 槽位合并
            slots = new NotificationSlots
            {
                Headline = string.IsNullOrWhiteSpace(incoming.Headline)
                    ? current.Slots?.Headline ?? ""
                    : incoming.Headline,
                Subline = string.IsNullOrWhiteSpace(incoming.Subline)
                    ? current.Slots?.Subline ?? ""
                    : incoming.Subline,
                Metric = incoming.Metric ?? current.Slots?.Metric,
                Facts = incoming.Facts.Count > 0 ? incoming.Facts : current.Slots?.Facts ?? [],
                Instruction = string.IsNullOrWhiteSpace(incoming.Instruction)
                    ? current.Slots?.Instruction ?? ""
                    : incoming.Instruction,
            };
        }
        return current with
        {
            Title = string.IsNullOrWhiteSpace(patch.Title) ? current.Title : patch.Title,
            Content = string.IsNullOrWhiteSpace(patch.Content) ? current.Content : patch.Content,
            Slots = slots,
            Image = string.IsNullOrWhiteSpace(patch.Image) ? current.Image : patch.Image.Trim(),
            Buttons = patch.Buttons is { Count: > 0 } ? patch.Buttons.ToList() : current.Buttons,
            ExpiresAt = patch.ExpiresAt ?? current.ExpiresAt,
        };
    }

    private bool IsDuplicateLocked(NotificationRequest request, DateTime now, out string reason)
    {
        reason = "";
        if (request.Priority == NotificationPriority.Emergency)
        {
            return false;
        }
        var key = string.IsNullOrWhiteSpace(request.DedupeKey)
            ? $"{request.Source}|{request.SourceId}|{request.Channel}|{request.Title}|{request.Content}"
            : request.DedupeKey;
        foreach (var stale in _dedupe.Where(p => now - p.Value > DedupeTtl).Select(p => p.Key).ToArray())
        {
            _dedupe.Remove(stale);
        }
        if (_dedupe.TryGetValue(key, out var last))
        {
            reason = $"去重键 {key} 于 {last:HH:mm:ss} 已发送";
            return true;
        }
        _dedupe[key] = now;
        return false;
    }

    private bool IsRateLimitedLocked(NotificationRequest request, DateTime now)
    {
        if (request.Priority == NotificationPriority.Emergency)
        {
            return false;
        }
        var limit = Config.NotificationSourceRateLimit.Value;
        if (limit <= 0)
        {
            return false;
        }
        if (!_rate.TryGetValue(request.Source, out var hits))
        {
            hits = new Queue<DateTime>();
            _rate[request.Source] = hits;
        }
        while (hits.Count > 0 && now - hits.Peek() > RateWindow)
        {
            hits.Dequeue();
        }
        if (hits.Count >= limit)
        {
            return true;
        }
        hits.Enqueue(now);
        return false;
    }

    private void RecordLocked(NotificationRequest request, string state, string reason)
    {
        _history.Add(new NotificationRecord
        {
            Id = request.Id,
            Source = request.Source,
            Channel = request.Channel,
            Priority = request.Priority,
            Severity = request.Severity,
            Title = request.Title,
            Content = string.IsNullOrWhiteSpace(request.Content) ? request.Slots?.Headline ?? "" : request.Content,
            Type = request.Type,
            State = state,
            Reason = reason,
            CreatedAt = request.CreatedAt,
            Read = state is "acked",
        });

        var limit = Math.Max(50, Config.NotificationHistoryLimit.Value);
        if (_history.Count > limit)
        {
            _history.RemoveRange(0, _history.Count - limit);
        }
    }

    private NotificationRecord? FindRecordLocked(string id)
    {
        for (var i = _history.Count - 1; i >= 0; i--)
        {
            if (_history[i].Id == id)
            {
                return _history[i];
            }
        }
        return null;
    }

    private void LoadHistory()
    {
        try
        {
            Directory.CreateDirectory(Paths.DataUser);
            if (!File.Exists(HistoryPath))
            {
                return;
            }
            var json = File.ReadAllText(HistoryPath);
            var items = JsonSerializer.Deserialize<List<NotificationRecord>>(json, JsonOptions);
            if (items is null)
            {
                return;
            }
            // 过滤旧记录
            var valid = items
                .Where(r => !string.IsNullOrWhiteSpace(r.Id) && r.CreatedAt != default)
                .ToList();
            var limit = Math.Max(50, Config.NotificationHistoryLimit.Value);
            _history.AddRange(valid.TakeLast(limit));
            Log.Info($"[通知中心] 历史已载入 {_history.Count} 条");
        }
        catch (Exception e)
        {
            Log.Warning($"[通知中心] 历史读取失败: {e.Message}");
        }
    }

    private void ScheduleSave()
    {
        if (Interlocked.Exchange(ref _savePending, 1) == 1)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(800);
            Interlocked.Exchange(ref _savePending, 0);
            SaveHistory();
        });
    }

    private void SaveHistory()
    {
        try
        {
            NotificationRecord[] snapshot;
            lock (_gate)
            {
                snapshot = _history.ToArray();
            }
            Directory.CreateDirectory(Paths.DataUser);
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            var temp = HistoryPath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, HistoryPath, true);
        }
        catch (Exception e)
        {
            Log.Warning($"[通知中心] 历史保存失败: {e.Message}");
        }
    }
}

/// <summary>兼容消费者</summary>
internal sealed class LegacyNotificationConsumer : INotificationConsumer
{
    private readonly NotificationManager _manager = new();
    private readonly Dictionary<string, NotifPopupWindow> _windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SystemToastHandle> _toasts = new(StringComparer.Ordinal);

    public bool CanConsume(NotificationRequest request) => true;

    public void Consume(NotificationRequest request, Action onFinished)
    {
        if (request.Type == NotifType.Corner && SystemToastService.Create(request) is { } toast)
        {
            toast.Closed = () =>
            {
                lock (_toasts)
                {
                    _toasts.Remove(request.Id);
                }
                MarkAck(request, toast.Acknowledged);
                onFinished();
            };
            if (toast.Show())
            {
                lock (_toasts)
                {
                    _toasts[request.Id] = toast;
                }
                return;
            }
            toast.Closed = null;
        }
        NotifPopupWindow? window = null;
        window = _manager.Show(request, () =>
        {
            lock (_windows)
            {
                _windows.Remove(request.Id);
            }
            MarkAck(request, window?.Acknowledged == true);
            onFinished();
        });
        if (window is null)
        {
            onFinished();
            return;
        }
        lock (_windows)
        {
            _windows[request.Id] = window;
        }
    }

    public void Update(NotificationRequest request)
    {
        SystemToastHandle? toast;
        lock (_toasts)
        {
            _toasts.TryGetValue(request.Id, out toast);
        }
        if (toast is not null)
        {
            RunOnUi(() => toast.Update(request));
            return;
        }
        NotifPopupWindow? window;
        lock (_windows)
        {
            _windows.TryGetValue(request.Id, out window);
        }
        if (window is not null)
        {
            RunOnUi(() => window.UpdateRequest(request));
        }
    }

    public void Dismiss(string id)
    {
        SystemToastHandle? toast;
        lock (_toasts)
        {
            _toasts.TryGetValue(id, out toast);
        }
        if (toast is not null)
        {
            RunOnUi(() => toast.Dismiss());
            return;
        }
        NotifPopupWindow? window;
        lock (_windows)
        {
            _windows.TryGetValue(id, out window);
        }
        window?.Close();
    }

    private static void MarkAck(NotificationRequest request, bool acknowledged)
    {
        if (!request.RequireAck)
        {
            return;
        }
        if (acknowledged)
        {
            NotificationCenter.Instance.MarkAcked(request.Id);
        }
        else
        {
            NotificationCenter.Instance.MarkUnread(request.Id);
        }
    }

    private static void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
