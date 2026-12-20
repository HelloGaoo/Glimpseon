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

// 通知契约
using System.Text.Json.Serialization;

namespace Glimpseon.Core;

public static class NotifType
{
    public const string Scroll = "scroll";
    public const string Corner = "corner";
    public const string Fullscreen = "fullscreen";
    // 纯语音
    public const string SpeakOnly = "speak";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotificationPriority
{
    Low,
    Normal,
    High,
    Emergency,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error,
    Critical,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotificationSpeakPolicy
{
    None,
    Once,
}

// 槽位
public sealed class NotificationSlots
{
    public string Headline { get; init; } = "";
    public string Subline { get; init; } = "";
    public NotificationMetric? Metric { get; init; }
    public List<NotificationFact> Facts { get; init; } = [];
    public string Instruction { get; init; } = "";
}

public sealed record NotificationMetric(string Value, string Unit = "", string Label = "", double? Progress = null);

public sealed record NotificationFact(string Label, string Value);

public sealed record NotificationButton(string Text, string Action = "");

// 通知请求
public sealed record NotificationRequest
{
    public string Type { get; init; } = "";
    public string Content { get; init; } = "";
    public int Speed { get; init; } = 5;
    public int Duration { get; init; } = 5;
    public string BgColor { get; init; } = "#000000";
    public int BgAlpha { get; init; } = 180;
    public string TextColor { get; init; } = "#ffffff";
    public int FontSize { get; init; } = 24;
    // 字重
    public int FontWeight { get; init; } = 1;
    public string TtsVoice { get; init; } = "zh-CN-XiaoxiaoNeural";
    public int TtsRate { get; init; } = 100;
    public int TtsVolume { get; init; } = 100;

    // 默认值兼容
    public string Id { get; init; } = "";
    public string Source { get; init; } = "";
    public string SourceId { get; init; } = "";
    public string SourceName { get; init; } = "";
    public string Channel { get; init; } = "default";
    public NotificationPriority Priority { get; init; } = NotificationPriority.Normal;
    public NotificationSeverity Severity { get; init; } = NotificationSeverity.Info;
    public string Title { get; init; } = "";
    public string DedupeKey { get; init; } = "";
    public bool RequireAck { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public NotificationSpeakPolicy SpeakPolicy { get; init; } = NotificationSpeakPolicy.None;
    public NotificationSlots? Slots { get; init; }
    public string Image { get; init; } = "";
    public List<NotificationButton> Buttons { get; init; } = [];
    // 字号标记
    public bool HasFontSize { get; init; }
    internal long Order { get; init; }
}
