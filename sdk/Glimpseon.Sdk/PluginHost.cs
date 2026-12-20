// Glimpseon SDK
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

// 插件基类与上下文
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;

namespace Glimpseon.Core;

public enum PluginClassPhase
{
    AfterSchool,
    Class,
    Break,
}

public sealed record PluginClassState
{
    public PluginClassPhase Phase { get; init; }
    public ScheduleRow? Current { get; init; }
    public ScheduleRow? Next { get; init; }
    public int BreakRemainingSeconds { get; init; }
}

public sealed record ScheduleRow(string Subject, string Teacher, string StartTime, string EndTime, int Index, bool IsCurrent, bool IsBreak, string BreakName, string? Mark = null);

public sealed record PluginRegion(int Id, string Name, double Lon, double Lat);

// 宿主能力桥
public interface IPluginHost
{
    string ConfigDirectory { get; }
    void LogInfo(string pluginId, string message);
    void LogWarning(string pluginId, string message);
    void LogError(string pluginId, string message);
    void RegisterComponent(string pluginId, ComponentDefinition definition, Func<JsonElement?, Control> factory);
    void RegisterScheduleProvider(string pluginId, string name, Func<List<ScheduleRow>> provider);
    void PushAnnouncement(string text);
    void Subscribe(string pluginId, string eventName, Action<object?> handler);
    DateTime GetNow();
    List<ScheduleRow> GetTodaySchedule();
    PluginClassState? GetClassState();
    JsonElement? GetWeather();
    string? GetPoetry();
    string? GetWallpaperPath();
    void ShowLegacyNotification(string pluginId, string content, int durationSeconds, string style, bool speak);
    string Notify(string pluginId, NotificationRequest request);
    bool UpdateNotification(string id, NotificationRequest patch);
    bool CancelNotification(string id);
    List<PluginRegion> GetRegions();
    List<string> SearchRegions(string keyword);
    (double? Lon, double? Lat) GetRegionCoordinates(string name);
}

public abstract class GlimpseonPlugin
{
    public PluginContext Context { get; internal set; } = null!;
    public abstract void OnLoad();
    public virtual void OnUnload() { }

    /// <summary>插件命令</summary>
    public virtual void OnCommand(string command, JsonObject? args) { }
}

public sealed class PluginContext
{
    private readonly IPluginHost _host;
    private readonly string _configPath;

    public string Id { get; }
    /// <summary>插件目录</summary>
    public string PluginDirectory { get; }
    public int ApiVersion { get; }

    internal PluginContext(IPluginHost host, string id, int apiVersion, string directory)
    {
        _host = host;
        Id = id;
        ApiVersion = apiVersion;
        PluginDirectory = directory;
        _configPath = Path.Combine(directory, "config.json");
    }

    public string HostConfigDirectory => _host.ConfigDirectory;

    public void LogInfo(string message) => _host.LogInfo(Id, message);
    public void LogWarning(string message) => _host.LogWarning(Id, message);
    public void LogError(string message) => _host.LogError(Id, message);

    public JsonObject ReadConfig()
    {
        try
        {
            if (File.Exists(_configPath) && JsonNode.Parse(File.ReadAllText(_configPath)) is JsonObject obj)
            {
                return obj;
            }
        }
        catch (Exception e)
        {
            LogWarning($"config.json 读取失败 用空对象: {e.Message}");
        }
        return new JsonObject();
    }

    public void WriteConfig(JsonObject config)
    {
        try
        {
            var dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(_configPath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e)
        {
            LogError($"config.json 写入失败: {e.Message}");
        }
    }

    public void RegisterComponent(ComponentDefinition definition, Func<JsonElement?, Control> factory)
        => _host.RegisterComponent(Id, definition, factory);

    public void RegisterScheduleProvider(string name, Func<List<ScheduleRow>> provider)
        => _host.RegisterScheduleProvider(Id, name, provider);

    public void PushAnnouncement(string text) => _host.PushAnnouncement(text);

    // 事件订阅

    public void SubscribeTimeTick(Action<DateTime> handler)
        => _host.Subscribe(Id, PluginApi.EventTimeTick, p => handler((DateTime)p!));

    public void SubscribeCourseChanged(Action<ScheduleRow?> handler)
        => _host.Subscribe(Id, PluginApi.EventCourseChanged, p => handler(p as ScheduleRow));

    public void SubscribeClassStateChanged(Action<PluginClassState> handler)
        => _host.Subscribe(Id, PluginApi.EventClassStateChanged, p => handler((PluginClassState)p!));

    public void SubscribeAppClosing(Action handler)
        => _host.Subscribe(Id, PluginApi.EventAppClosing, _ => handler());

    // 状态拉取

    public DateTime GetNow() => _host.GetNow();

    public List<ScheduleRow> GetTodaySchedule() => _host.GetTodaySchedule();

    public ScheduleRow? GetCurrentCourse()
        => _host.GetTodaySchedule().FirstOrDefault(r => r.IsCurrent);

    public PluginClassState? GetClassState() => _host.GetClassState();

    public JsonElement? GetWeather() => _host.GetWeather();

    public string? GetPoetry() => _host.GetPoetry();

    public string? GetWallpaperPath() => _host.GetWallpaperPath();

    public List<PluginRegion> GetRegions() => _host.GetRegions();

    public List<string> SearchRegions(string keyword) => _host.SearchRegions(keyword);

    public (double? Lon, double? Lat) GetRegionCoordinates(string name) => _host.GetRegionCoordinates(name);

    /// <summary>弹通知 style: corner/scroll/fullscreen</summary>
    /// <param name="speak">是否朗读</param>
    [Obsolete("改用 Notify(NotificationRequest)")]
    public void ShowNotification(string content, int durationSeconds = 5, string style = "corner", bool speak = false)
        => _host.ShowLegacyNotification(Id, content ?? "", durationSeconds, style ?? "", speak);

    /// <summary>发送通知</summary>
    public string Notify(NotificationRequest request) => _host.Notify(Id, request);

    public bool UpdateNotification(string id, NotificationRequest patch) => _host.UpdateNotification(id, patch);

    public bool CancelNotification(string id) => _host.CancelNotification(id);
}
