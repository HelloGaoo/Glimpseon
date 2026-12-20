using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Glimpseon.Core;

namespace EarthquakeWarning;

public sealed class EarthquakeWarningPlugin : GlimpseonPlugin
{
    private const string Endpoint = "https://srv.sec.miui.com/earthquake/warning/records";
    private const string SigningKeyBase64 = "N2h0cjUyMzgtYThjZi0zazc5LWVjNzMtNzUzODIxNDVuczVj";
    private const double DefaultLatitude = 39.9042;
    private const double DefaultLongitude = 116.4074;

    // 演练震中
    private readonly record struct Epicenter(string Name, double Latitude, double Longitude);

    private static readonly Epicenter[] RandomEpicenters =
    [
        new("四川省汶川县", 31.47, 103.58),
        new("四川省北川县", 31.83, 104.47),
        new("四川省青川县", 32.58, 105.24),
        new("四川省九寨沟县", 33.26, 103.92),
        new("四川省芦山县", 30.31, 102.94),
        new("四川省宝兴县", 30.37, 102.81),
        new("四川省康定市", 30.05, 101.96),
        new("四川省泸定县", 29.62, 102.00),
        new("四川省石棉县", 29.23, 102.36),
        new("四川省马尔康市", 31.90, 102.21),
        new("四川省茂县", 31.68, 103.85),
        new("青海省玉树市", 33.00, 97.01),
        new("云南省鲁甸县", 27.10, 103.32),
        new("云南省巧家县", 26.91, 102.93),
        new("云南省盈江县", 24.71, 97.93),
        new("云南省景谷县", 23.50, 100.70),
        new("云南省大理市", 25.61, 100.27),
        new("四川省西昌市", 27.89, 102.26),
        new("甘肃省积石山县", 35.72, 102.83),
        new("青海省门源县", 37.38, 101.62),
        new("新疆阿克苏地区", 41.17, 80.26),
        new("西藏林芝市", 29.65, 94.36),
        new("台湾花莲县", 23.99, 121.60),
        new("河北省唐山市", 39.63, 118.18),
        new("河北省邢台市", 37.07, 114.50),
    ];

    private readonly object _testLock = new();
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _testCts;
    private string? _testNotificationId;
    private volatile bool _testActive;

    private double _latitude = DefaultLatitude;
    private double _longitude = DefaultLongitude;
    private string _positionCity = "";

    private string? _lastEventKey;
    private string? _lastAlertEventId;
    private string? _activeNotificationId;
    private string? _activeEventId;
    private bool _speakEnabled;
    private double _speakThreshold = 4.0;
    private double _threshold = 3.0;
    private string _instruction = "请就近躲避，保护头部";

    // 运行状态
    private string _statusState = "启动中";
    private string _lastError = "";
    private string _lastEvent = "无";
    private DateTime _statusWrittenAt = DateTime.MinValue;

    public override void OnLoad()
    {
        var config = Context.ReadConfig();
        _threshold = ReadDouble(config, "intensityThreshold", 3.0);
        var poll = Math.Clamp(config["pollSeconds"]?.GetValue<int>() ?? 1, 1, 10);
        _speakEnabled = config["speakEnabled"]?.GetValue<bool>() ?? true;
        _speakThreshold = ReadDouble(config, "speakThreshold", 4.0);
        var instruction = "";
        try
        {
            instruction = config["instruction"]?.GetValue<string>()?.Trim() ?? "";
        }
        catch
        {
            // 默认提示
        }
        _instruction = instruction.Length > 0 ? instruction : "请就近躲避，保护头部";

        LoadState();
        SyncPosition(true);
        _cts = new CancellationTokenSource();
        _statusState = "监听中";
        WriteStatus(true);
        _ = Task.Run(() => PollAsync(poll, _cts.Token));
        Context.LogInfo($"已启动 位置={PositionText} 阈值={_threshold} 播报={_speakEnabled}");
    }

    public override void OnUnload()
    {
        _statusState = "已停止";
        WriteStatus(true);
        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // 退出忽略
        }
        _cts?.Dispose();
        _cts = null;

        CancellationTokenSource? testCts;
        string? testId;
        lock (_testLock)
        {
            testCts = _testCts;
            _testCts = null;
            testId = _testNotificationId;
            _testNotificationId = null;
            _testActive = false;
        }
        try
        {
            testCts?.Cancel();
        }
        catch
        {
            // 退出忽略
        }
        testCts?.Dispose();
        if (!string.IsNullOrEmpty(testId))
        {
            Context.CancelNotification(testId);
        }
    }

    // 演练命令
    public override void OnCommand(string command, JsonObject? args)
    {
        if (!string.Equals(command, "test.alert", StringComparison.OrdinalIgnoreCase))
        {
            Context.LogWarning($"未知命令 {command}");
            return;
        }
        if (_testActive)
        {
            InterruptTest();
        }
        else
        {
            StartRandomTest();
        }
    }

    private string PositionText => string.IsNullOrEmpty(_positionCity)
        ? $"{_latitude:F4}, {_longitude:F4}"
        : $"{_positionCity} {_latitude:F4}, {_longitude:F4}";

    // 上报状态
    private void WriteStatus(bool force = false)
    {
        if (!force && (DateTime.Now - _statusWrittenAt).TotalSeconds < 5)
        {
            return;
        }
        try
        {
            var status = new JsonObject
            {
                ["state"] = _statusState,
                ["position"] = PositionText,
                ["pollAt"] = DateTime.Now.ToString("HH:mm:ss"),
                ["lastEvent"] = _lastEvent,
                ["lastError"] = string.IsNullOrEmpty(_lastError) ? "无" : _lastError,
                ["testActive"] = _testActive,
            };
            File.WriteAllText(Path.Combine(Context.PluginDirectory, "status.json"),
                status.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            _statusWrittenAt = DateTime.Now;
        }
        catch
        {
            // 写失败忽略
        }
    }

    // 位置同步
    private void SyncPosition(bool force = false)
    {
        var (lat, lng, city) = ResolvePosition();
        var changed = force
            || Math.Abs(lat - _latitude) > 1e-6
            || Math.Abs(lng - _longitude) > 1e-6
            || !string.Equals(city, _positionCity, StringComparison.Ordinal);
        _latitude = lat;
        _longitude = lng;
        _positionCity = city;
        if (changed)
        {
            Context.LogInfo($"位置已同步 {PositionText}");
            WriteStatus(true);
        }
    }

    // 宿主位置
    private (double Lat, double Lng, string City) ResolvePosition()
    {
        try
        {
            var path = Path.Combine(Context.HostConfigDirectory, "config.json");
            if (File.Exists(path)
                && JsonNode.Parse(File.ReadAllText(path)) is JsonObject root
                && root["Weather"] is JsonObject weather)
            {
                var city = weather["City"]?.GetValue<string>()?.Trim() ?? "";
                var source = weather["Source"]?.GetValue<string>() ?? "city";
                var hostLat = ReadDouble(weather, "Latitude", 0);
                var hostLng = ReadDouble(weather, "Longitude", 0);
                // 直填优先
                if (!string.Equals(source, "latlon", StringComparison.OrdinalIgnoreCase)
                    && city.Length > 0
                    && TryResolveCity(city, out var cityCoord))
                {
                    return (cityCoord.Lat, cityCoord.Lng, city);
                }
                if (hostLat != 0 && hostLng != 0)
                {
                    var label = city.Length > 0 ? city : "宿主坐标";
                    return (hostLat, hostLng, label);
                }
                if (city.Length > 0 && TryResolveCity(city, out var fallback))
                {
                    return (fallback.Lat, fallback.Lng, city);
                }
            }
        }
        catch (Exception e)
        {
            Context.LogWarning($"读取宿主地区设置失败 {e.Message}");
        }
        return (DefaultLatitude, DefaultLongitude, "北京市");
    }

    // 城市解析
    private bool TryResolveCity(string name, out (double Lat, double Lng) coord)
    {
        coord = default;
        try
        {
            var (lon, lat) = Context.GetRegionCoordinates(name);
            if (lon is > 0 && lat is > 0)
            {
                coord = (lat.Value, lon.Value);
                return true;
            }
            var keyword = name.TrimEnd('市', '县', '区', '旗').Trim();
            if (keyword.Length < 2)
            {
                return false;
            }
            foreach (var hit in Context.SearchRegions(keyword)
                         .OrderBy(n => n.Length)
                         .ThenBy(n => n, StringComparer.Ordinal)
                         .Take(8))
            {
                var (hlon, hlat) = Context.GetRegionCoordinates(hit);
                if (hlon is > 0 && hlat is > 0)
                {
                    coord = (hlat.Value, hlon.Value);
                    return true;
                }
            }
        }
        catch
        {
            // 回退宿主
        }
        return false;
    }

    private async Task PollAsync(int poll, CancellationToken token)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var lastSync = DateTime.MinValue;
        while (!token.IsCancellationRequested)
        {
            // 定期复核
            if ((DateTime.Now - lastSync).TotalSeconds >= 30)
            {
                lastSync = DateTime.Now;
                try
                {
                    SyncPosition();
                }
                catch (Exception e)
                {
                    Context.LogWarning($"位置同步失败 {e.Message}");
                }
            }
            try
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["version"] = "2",
                    ["sign"] = Sign("2"),
                });
                using var response = await http.PostAsync(Endpoint, form, token);
                response.EnsureSuccessStatusCode();
                _statusState = "监听中";
                _lastError = "";
                WriteStatus();
                var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
                var record = (json?["data"] as JsonArray)?
                    .Select(n => n as JsonObject)
                    .Where(n => n is not null)
                    .OrderByDescending(n => n!["updateAt"]?.GetValue<long>() ?? 0)
                    .FirstOrDefault();

                if (record is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(poll), token);
                    continue;
                }

                var eventId = record["eventId"]?.GetValue<long>() ?? 0;
                var update = record["update"]?.GetValue<int>() ?? 0;
                var key = $"{eventId}:{update}";
                if (eventId == 0 || key == _lastEventKey)
                {
                    await Task.Delay(TimeSpan.FromSeconds(poll), token);
                    continue;
                }
                var magnitude = record["magnitude"]?.GetValue<double>() ?? 0;
                var depth = record["depth"]?.GetValue<double>() ?? 10;
                if (depth <= 0 || depth > 1000)
                {
                    depth = 10;
                }
                var eLat = record["latitude"]?.GetValue<double>() ?? 0;
                var eLng = record["longitude"]?.GetValue<double>() ?? 0;
                var epicenter = ExpandEpicenterName(record["epicenter"]?.GetValue<string>() ?? "未知");
                var startAt = record["startAt"]?.GetValue<long>() ?? 0;

                var distance = Distance(_latitude, _longitude, eLat, eLng);
                var intensity = Intensity(magnitude, distance, depth, eLng);
                if (intensity < _threshold)
                {
                    await Task.Delay(TimeSpan.FromSeconds(poll), token);
                    continue;
                }
                _lastEventKey = key;
                SaveState();

                var travel = Countdown(depth, distance);
                var elapsed = startAt > 0
                    ? Math.Max(0, (DateTimeOffset.Now.ToUnixTimeMilliseconds() - startAt) / 1000.0)
                    : 0;
                // 过期不补报
                if (elapsed > travel + 120)
                {
                    await Task.Delay(TimeSpan.FromSeconds(poll), token);
                    continue;
                }
                var seconds = Math.Max(0, travel - elapsed);

                var actionId = eventId.ToString();
                if (actionId == _lastAlertEventId)
                {
                    // 同事件刷新
                    if (actionId == _activeEventId && _activeNotificationId is { } activeId)
                    {
                        var patch = BuildRequest(epicenter, magnitude, depth, distance, intensity,
                            eLat, eLng, startAt, seconds, false, _speakEnabled && intensity >= _speakThreshold);
                        Context.UpdateNotification(activeId, new NotificationRequest
                        {
                            Title = patch.Title,
                            Slots = patch.Slots,
                        });
                        _lastEvent = $"{epicenter} M{magnitude:F1} 烈度{intensity:F1}";
                        WriteStatus(true);
                    }
                    await Task.Delay(TimeSpan.FromSeconds(poll), token);
                    continue;
                }
                _lastAlertEventId = actionId;
                SaveState();

                var speak = _speakEnabled && intensity >= _speakThreshold;
                _lastEvent = $"{epicenter} M{magnitude:F1} 烈度{intensity:F1}";
                var id = Context.Notify(BuildRequest(epicenter, magnitude, depth, distance, intensity,
                    eLat, eLng, startAt, seconds, false, speak));
                _activeEventId = actionId;
                _activeNotificationId = id;
                WriteStatus(true);
                Context.LogInfo($"预警 {epicenter} M{magnitude:F1} 烈度{intensity:F1} 倒计时{seconds:F0}s id={id}");
                _ = CountdownAsync(id, seconds, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                Context.LogWarning($"轮询失败 5 秒后重试: {e.Message}");
                _lastError = e.Message;
                _statusState = "查询失败";
                WriteStatus(true);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(poll), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static readonly object NearbyLock = new();
    private static List<Epicenter>? _nearbyCache;
    private static double _nearbyLat;
    private static double _nearbyLng;

    // 就近震中
    private List<Epicenter> NearbyCities()
    {
        lock (NearbyLock)
        {
            if (_nearbyCache is not null
                && Math.Abs(_nearbyLat - _latitude) < 1e-4
                && Math.Abs(_nearbyLng - _longitude) < 1e-4)
            {
                return _nearbyCache;
            }
            var list = new List<Epicenter>();
            try
            {
                var regions = Context.GetRegions();
                var names = new Dictionary<int, string>();
                foreach (var region in regions)
                {
                    names[region.Id] = region.Name;
                }
                foreach (var region in regions)
                {
                    var (id, name, lon, lat) = (region.Id, region.Name, region.Lon, region.Lat);
                    // 县级行政区
                    if (id < 10000 || string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }
                    if (name is "市辖区" or "省直辖县级行政区划" or "自治区直辖县级行政区划")
                    {
                        continue;
                    }
                    var distance = Distance(_latitude, _longitude, lat, lon);
                    if (distance is >= 20 and <= 300)
                    {
                        list.Add(new Epicenter(FullRegionName(id, name, names), lat, lon));
                    }
                }
            }
            catch (Exception e)
            {
                Context.LogWarning($"地区库读取失败 {e.Message}");
            }
            _nearbyLat = _latitude;
            _nearbyLng = _longitude;
            _nearbyCache = list;
            Context.LogInfo($"随机震中候选 {list.Count} 个 (20–300 km)");
            return list;
        }
    }

    // 补全省市
    private string ExpandEpicenterName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)
            || name.Contains('省')
            || name.Contains("自治区")
            || name.Contains("特别行政区"))
        {
            return name;
        }
        try
        {
            var regions = Context.GetRegions();
            var hit = regions.FirstOrDefault(r => r.Name == name);
            if (hit.Id > 0)
            {
                var names = new Dictionary<int, string>();
                foreach (var region in regions)
                {
                    names[region.Id] = region.Name;
                }
                return FullRegionName(hit.Id, hit.Name, names);
            }
        }
        catch
        {
            // 保留原名
        }
        return name;
    }

    // 行政编码
    private static string FullRegionName(int id, string county, IReadOnlyDictionary<int, string> names)
    {
        names.TryGetValue(id / 10000, out var province);
        names.TryGetValue(id / 100, out var city);
        if (city is not null
            && (city.Contains("直辖县级行政区划") || city == "市辖区"))
        {
            city = null;
        }
        var parts = new List<string>(3);
        if (!string.IsNullOrEmpty(province))
        {
            parts.Add(province);
        }
        if (!string.IsNullOrEmpty(city) && city != province)
        {
            parts.Add(city);
        }
        if (county != city && county != province)
        {
            parts.Add(county);
        }
        return string.Concat(parts);
    }

    private Epicenter PickEpicenter()
    {
        var random = Random.Shared;
        var pool = NearbyCities();
        if (pool.Count > 0)
        {
            return pool[random.Next(pool.Count)];
        }
        var fallback = RandomEpicenters
            .Select(e => (Epicenter: e, Distance: Distance(_latitude, _longitude, e.Latitude, e.Longitude)))
            .OrderBy(x => x.Distance)
            .Take(3)
            .Select(x => x.Epicenter)
            .ToList();
        return fallback[random.Next(fallback.Count)];
    }

    // 反解震级
    private static double SolveMagnitude(double targetIntensity, double distance, double depth, double longitude)
    {
        var low = 3.5;
        var high = 8.0;
        for (var i = 0; i < 26; i++)
        {
            var mid = (low + high) / 2;
            if (Intensity(mid, distance, depth, longitude) < targetIntensity)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }
        return Math.Round(Math.Clamp((low + high) / 2, 4.0, 7.8), 1);
    }

    // 随机演练
    private void StartRandomTest()
    {
        SyncPosition(true);
        var random = Random.Shared;
        var spot = PickEpicenter();
        var depth = Math.Round(8 + random.NextDouble() * 14);
        var distance = Distance(_latitude, _longitude, spot.Latitude, spot.Longitude);
        // 目标烈度 3–5.5
        var target = 3.0 + random.NextDouble() * 2.5;
        var magnitude = SolveMagnitude(target, distance, depth, spot.Longitude);
        var intensity = Intensity(magnitude, distance, depth, spot.Longitude);
        var seconds = Math.Max(3, Math.Round(Countdown(depth, distance)));

        var cts = new CancellationTokenSource();
        lock (_testLock)
        {
            _testCts = cts;
            _testActive = true;
            _testNotificationId = null;
        }
        _lastEvent = $"演练 {spot.Name} M{magnitude:F1} 烈度{intensity:F1}";
        _statusState = "演练播报中";
        WriteStatus(true);
        Context.LogInfo($"随机演练 {spot.Name} M{magnitude:F1} 深{depth:F0}km 震中距{distance:F0}km " +
                        $"烈度{intensity:F1} 倒计时{seconds:F0}s");
        _ = Task.Run(() => RunTestAsync(spot, magnitude, depth, distance, intensity, seconds, cts));
    }

    private async Task RunTestAsync(Epicenter spot, double magnitude, double depth, double distance,
        double intensity, double seconds, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            var speak = _speakEnabled;
            var startAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            var startTime = DateTimeOffset.FromUnixTimeMilliseconds(startAt).LocalDateTime;
            var arrival = startTime.AddSeconds(seconds);
            var id = Context.Notify(BuildRequest(spot.Name, magnitude, depth, distance, intensity,
                spot.Latitude, spot.Longitude, startAt, seconds, true, speak));
            lock (_testLock)
            {
                _testNotificationId = id;
            }
            Context.LogInfo($"演练播报已弹出 {spot.Name} id={id}");

            var remaining = seconds;
            while (remaining > 0 && !token.IsCancellationRequested)
            {
                await Task.Delay(1000, token);
                remaining -= 1;
                Context.UpdateNotification(id, new NotificationRequest
                {
                    Slots = new NotificationSlots
                    {
                        Metric = new NotificationMetric($"{Math.Max(0, remaining):F0}", "秒", "P 波预计到达",
                            Math.Clamp(1 - remaining / 60.0, 0, 1)),
                    },
                });
            }
            if (token.IsCancellationRequested)
            {
                return;
            }

            // 已到达
            Context.UpdateNotification(id, new NotificationRequest
            {
                Title = "地震预警演练",
                Slots = new NotificationSlots
                {
                    Headline = spot.Name,
                    Subline = $"M{magnitude:F1} · 本地烈度 {intensity:F1}\n" +
                              $"北纬 {spot.Latitude:F2}° · 东经 {spot.Longitude:F2}°",
                    Metric = new NotificationMetric("0", "秒", "P 波已到达", 1),
                    Facts =
                    [
                        new NotificationFact("深度", $"{depth:F0} km"),
                        new NotificationFact("震中距", $"{distance:F0} km"),
                        new NotificationFact("发震时刻", startTime.ToString("HH:mm:ss")),
                        new NotificationFact("预计到达", arrival.ToString("HH:mm:ss")),
                    ],
                    Instruction = "演练：请就近躲避，保护头部",
                },
                Duration = 8,
            });
            _lastEvent = $"演练 {spot.Name} 已到达";
            WriteStatus(true);
            await Task.Delay(TimeSpan.FromSeconds(8), token);
            Context.CancelNotification(id);
            _statusState = "监听中";
        }
        catch (OperationCanceledException)
        {
            // 中断收尾
        }
        catch (Exception e)
        {
            Context.LogWarning($"演练失败 {e.Message}");
            _lastError = e.Message;
        }
        finally
        {
            EndTest(cts, null);
            cts.Dispose();
        }
    }

    private void InterruptTest()
    {
        CancellationTokenSource? cts;
        string? id;
        lock (_testLock)
        {
            cts = _testCts;
            id = _testNotificationId;
        }
        if (cts is null)
        {
            return;
        }
        try
        {
            cts.Cancel();
        }
        catch
        {
            // 已取消
        }
        if (!string.IsNullOrEmpty(id))
        {
            Context.CancelNotification(id);
        }
        _statusState = "监听中";
        EndTest(cts, "已中断");
        Context.LogInfo("随机演练已中断");
    }

    private void EndTest(CancellationTokenSource cts, string? reason)
    {
        lock (_testLock)
        {
            if (!ReferenceEquals(_testCts, cts))
            {
                return;
            }
            _testCts = null;
            _testNotificationId = null;
            _testActive = false;
        }
        if (reason is not null)
        {
            _lastEvent = $"演练 {reason}";
        }
        WriteStatus(true);
    }

    private NotificationRequest BuildRequest(string epicenter, double magnitude, double depth, double distance,
        double intensity, double epicenterLat, double epicenterLng, long startAt, double seconds, bool test,
        bool speak)
    {
        var time = startAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(startAt).LocalDateTime : DateTime.Now;
        var arrived = seconds <= 0;
        var arrival = arrived ? DateTime.Now : time.AddSeconds(seconds);
        var spoken = speak
            ? arrived
                ? $"{epicenter}发生{magnitude:F1}级地震，本地预估烈度{intensity:F1}度，地震波已到达"
                : $"{epicenter}发生{magnitude:F1}级地震，本地预估烈度{intensity:F1}度，{seconds:F0}秒后到达"
            : $"{epicenter} M{magnitude:F1}";
        return new NotificationRequest
        {
            Type = NotifType.Fullscreen,
            Title = test ? "地震预警演练" : "地震预警",
            Content = spoken,
            Source = $"plugin:{Context.Id}",
            Channel = test ? "drill" : "alert",
            // 烈度分级
            Severity = intensity >= 4.5 ? NotificationSeverity.Critical : NotificationSeverity.Warning,
            // 演练优先级
            Priority = test ? NotificationPriority.High : NotificationPriority.Emergency,
            RequireAck = !test,
            Duration = test ? Math.Max(8, (int)seconds + 12) : 30,
            TtsVoice = speak ? "zh-CN-XiaoxiaoNeural" : "done",
            SpeakPolicy = speak ? NotificationSpeakPolicy.Once : NotificationSpeakPolicy.None,
            Slots = new NotificationSlots
            {
                Headline = epicenter,
                Subline = $"M{magnitude:F1} · 本地烈度 {intensity:F1}\n" +
                          $"北纬 {epicenterLat:F2}° · 东经 {epicenterLng:F2}°",
                Metric = new NotificationMetric($"{seconds:F0}", "秒", arrived ? "P 波已到达" : "P 波预计到达",
                    arrived ? 1 : Math.Clamp(1 - seconds / 60.0, 0, 1)),
                Facts =
                [
                    new NotificationFact("深度", $"{depth:F0} km"),
                    new NotificationFact("震中距", $"{distance:F0} km"),
                    new NotificationFact("发震时刻", time.ToString("HH:mm:ss")),
                    new NotificationFact("预计到达", arrival.ToString("HH:mm:ss")),
                ],
                Instruction = test ? $"演练：{_instruction}" : _instruction,
            },
        };
    }

    private async Task CountdownAsync(string id, double seconds, CancellationToken token)
    {
        var remaining = seconds;
        while (remaining > 0 && !token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            remaining -= 1;
            var arrived = remaining <= 0;
            Context.UpdateNotification(id, new NotificationRequest
            {
                Slots = new NotificationSlots
                {
                    Metric = new NotificationMetric($"{Math.Max(0, remaining):F0}", "秒",
                        arrived ? "P 波已到达" : "P 波预计到达",
                        arrived ? 1 : Math.Clamp(1 - remaining / 60.0, 0, 1)),
                },
            });
        }
    }

    private string StatePath => Path.Combine(Context.PluginDirectory, "state.json");

    private void LoadState()
    {
        try
        {
            if (File.Exists(StatePath)
                && JsonNode.Parse(File.ReadAllText(StatePath)) is JsonObject state)
            {
                _lastEventKey = state["lastKey"]?.GetValue<string>();
                _lastAlertEventId = state["lastActionId"]?.GetValue<string>();
            }
        }
        catch
        {
            // 忽略损坏
        }
    }

    private void SaveState()
    {
        try
        {
            var state = new JsonObject
            {
                ["lastKey"] = _lastEventKey,
                ["lastActionId"] = _lastAlertEventId,
            };
            File.WriteAllText(StatePath, state.ToJsonString());
        }
        catch
        {
            // 写失败忽略
        }
    }

    private static string Sign(string version)
    {
        var canonical = $"version={version}";
        var signingKey = Encoding.UTF8.GetString(Convert.FromBase64String(SigningKeyBase64));
        var payload = Encoding.UTF8.GetBytes($"{canonical}&{signingKey}");
        var encoded = Convert.ToBase64String(payload);
        return Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(encoded)));
    }

    private static double Distance(double lat1, double lng1, double lat2, double lng2)
    {
        const double radius = 6378.137;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLng = (lng2 - lng1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180)
            * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return Math.Round(2 * Math.Asin(Math.Sqrt(a)) * radius, 2);
    }

    // 烈度衰减
    private static double Intensity(double magnitude, double distance, double depth, double longitude)
    {
        var hypo = Math.Sqrt(distance * distance + depth * depth);
        double aLong, b, cLong, rLong, aShort, cShort, rShort;
        if (longitude >= 105)
        {
            aLong = 5.019; b = 1.446; cLong = 4.136; rLong = 24;
            aShort = 2.240; cShort = 3.070; rShort = 9;
        }
        else
        {
            aLong = 5.253; b = 1.398; cLong = 4.164; rLong = 26;
            aShort = 2.019; cShort = 2.943; rShort = 8;
        }
        var longAxis = aLong + b * magnitude - cLong * Math.Log10(hypo + rLong);
        var shortAxis = aShort + b * magnitude - cShort * Math.Log10(hypo + rShort);
        return Math.Clamp((longAxis + shortAxis) / 2, 0, 12);
    }

    // P 波走时
    private static double Countdown(double depth, double distance) =>
        Math.Sqrt(distance * distance + depth * depth) / 6.0;

    private static double ReadDouble(JsonObject config, string key, double fallback)
    {
        try
        {
            return config[key]?.GetValue<double>() ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
