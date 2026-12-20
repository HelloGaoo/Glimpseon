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

// PreviewSamples
using System.Text.Json;
using System.Text.Json.Nodes;
using Glimpseon.Core.Services;

namespace Glimpseon.Core;

public static class PreviewSamples
{
    // 示例版本
    public const int Revision = 1;

    private static readonly AsyncLocal<int> Depth = new();

    public static bool Active => Depth.Value > 0;

    public static IDisposable Begin()
    {
        Depth.Value++;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done)
            {
                return;
            }
            _done = true;
            Depth.Value = Math.Max(0, Depth.Value - 1);
        }
    }

    // 预览定格周三 09:27
    private static readonly Lazy<DateTime> FrozenMoment = new(() =>
    {
        var d = DateTime.Today;
        while (d.DayOfWeek != DayOfWeek.Wednesday)
        {
            d = d.AddDays(1);
        }
        return d.AddHours(9).AddMinutes(27).AddSeconds(12);
    });

    // 课表预览时刻
    public static DateTime TimetableNow => Active ? FrozenMoment.Value : AppUtils.PreciseNow();

    // 随包示例图
    private static readonly Lazy<byte[]?> AlbumPhotoBytes = new(() => ReadAsset("Assets/preview/nusa_penida.jpg"));
    private static readonly Lazy<byte[]?> MediaCoverBytes = new(() => ReadAsset("Assets/preview/ghost_cover.jpg"));

    public static byte[]? AlbumPhoto => AlbumPhotoBytes.Value;

    public static byte[]? MediaCover => MediaCoverBytes.Value;

    private static byte[]? ReadAsset(string relativePath)
    {
        try
        {
            var path = Paths.GetResourcePath(relativePath);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e)
        {
            Log.Debug($"[预览] 示例图读取失败 {relativePath}: {e.Message}");
            return null;
        }
    }

    public static JsonElement? ConfigFor(string componentId)
    {
        if (!Active)
        {
            return null;
        }
        var today = DateTime.Today;
        var gaokao = new DateTime(today.Year, 6, 7);
        if (gaokao <= today)
        {
            gaokao = gaokao.AddYears(1);
        }
        return componentId switch
        {
            "countdown_event" => JsonSerializer.SerializeToElement(new
            {
                event_name = "期末考试",
                target_time = today.AddDays(40).ToString("yyyy-MM-dd") + " 09:00",
            }),
            "countdown_days" => JsonSerializer.SerializeToElement(new
            {
                event_name = "高考",
                target_date = gaokao.ToString("yyyy-MM-dd"),
            }),
            "school_info_class_info" => Json("""
                {"school":"扎啤中学","class":"汽修二班","count":"42","slogan":"无限进步",
                 "class_size":30,"school_size":17,"count_size":14,"slogan_size":16}
                """),
            _ => null,
        };
    }

    public static bool TryGetCache(string name, out JsonElement content)
    {
        if (!Active)
        {
            content = default;
            return false;
        }
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        switch (name)
        {
            case "weather":
                content = Weather;
                return true;
            case "daily_word":
                content = JsonSerializer.SerializeToElement(new
                {
                    date = today,
                    word = new
                    {
                        word = "solitude",
                        phonetic = "/ˈsɒlɪtjuːd/",
                        translation = "n. 独处；孤独",
                        examples = new[]
                        {
                            new
                            {
                                text = "She enjoyed the solitude of dawn.",
                                translation = "她享受黎明时的独处。",
                            },
                        },
                    },
                });
                return true;
            case "daily_sentence":
                content = JsonSerializer.SerializeToElement(new
                {
                    date = today,
                    sentence = new
                    {
                        content = "A journey of a thousand miles begins with a single step.",
                        note = "千里之行 始于足下。",
                        translation = "千里之行 始于足下。",
                    },
                });
                return true;
            case "poetry":
                content = JsonSerializer.SerializeToElement("行到水穷处，坐看云起时。——王维《终南别业》");
                return true;
            case "history_today":
                content = JsonSerializer.SerializeToElement(new
                {
                    date = DateTime.Today.ToString("M月d日"),
                    events = new object[]
                    {
                        new { year = "1783", title = "人类首次乘热气球升空", link = "" },
                        new { year = "1877", title = "爱迪生宣布发明留声机", link = "" },
                        new { year = "1962", title = "中国对印自卫反击战结束", link = "" },
                        new { year = "1984", title = "中国第一座南极科考站奠基", link = "" },
                        new { year = "2013", title = "中国成功发射遥感卫星", link = "" },
                    },
                });
                return true;
            case "exchange_rates":
                content = Json("""
                    {"rates":{"USD":0.1412,"EUR":0.1305,"JPY":21.65,"HKD":1.0987,"GBP":0.1123}}
                    """);
                return true;
            case "news_baidu":
                content = News(
                    "寒潮蓝色预警发布 中东部大部降温 6～10℃",
                    "国产大模型开源新版 推理成本再降",
                    "全国铁路今日预计发送旅客 1280 万人次",
                    "冬季流感高发 医生提醒三类人尽早接种");
                return true;
            case "news_weibo":
                content = News(
                    "校园歌手大赛决赛今晚开唱",
                    "冷空气到货 你的秋裤准备好了吗",
                    "年度电影票房突破 500 亿",
                    "高校公布寒假时间 最长 54 天");
                return true;
            case "news_jinritoutiao":
                content = News(
                    "多所高校发布 2027 年招生新政",
                    "新能源汽车 11 月销量同比增长 32%",
                    "滑雪装备销量走俏 南方订单增长明显",
                    "人工智能加速落地 制造业迎来新改造");
                return true;
            case "news_tenxunwang":
                content = News(
                    "城市更新项目启动 加装电梯提速",
                    "数字人民币试点扩容 覆盖更多场景",
                    "全国羽毛球联赛总决赛开赛",
                    "冬季旅游升温 冰雪游预订翻倍");
                return true;
            case "news_cctv":
                content = News(
                    "推动高质量发展取得新成效",
                    "冬春农田水利建设加快推进",
                    "国际友好城市交流活动在杭州举行",
                    "全国消费市场持续回暖");
                return true;
            default:
                content = default;
                return false;
        }
    }

    public const string StickyNoteText = "周五前交物理实验报告\n记得带《红楼梦》和画笔";

    public static JsonArray HomeworkSections() => (JsonArray)JsonNode.Parse("""
        [{"title":"语文","items":[
           {"text":"背诵《赤壁赋》","done":false},
           {"text":"文言文练习册 P42","done":true}]},
         {"title":"数学","items":[
           {"text":"订正周测卷","done":false},
           {"text":"预习导数应用","done":false}]},
         {"title":"英语","items":[
           {"text":"背诵 Unit 5 单词","done":true},
           {"text":"阅读训练两篇","done":false}]}]
        """)!;

    public static List<Announcement> AnnouncementItems() =>
    [
        new("周五下午校园歌手大赛决赛 请准时到场",
            FrozenMoment.Value.AddHours(-2).ToString("yyyy-MM-dd HH:mm")),
        new("冬季长跑活动下周开始 请同学们准备好运动装备",
            FrozenMoment.Value.AddDays(-1).ToString("yyyy-MM-dd HH:mm")),
        new("图书馆新到一批科普读物 欢迎借阅",
            FrozenMoment.Value.AddDays(-2).ToString("yyyy-MM-dd HH:mm")),
    ];

    public static MediaInfo Media => new()
    {
        // GHOST 270s
        Title = "妄想感傷代償連盟",
        Artist = "DECO*27 / 初音ミク",
        Album = "GHOST",
        PlaybackStatus = "playing",
        // 定格 3:07 副歌
        PositionMs = 187000,
        DurationMs = 270000,
        IsPlaying = true,
        AppName = "网易云音乐",
        SongId = "432486474",
        ThumbnailData = MediaCover,
    };

    public static Lyrics MediaLyrics => new()
    {
        Lines = new List<LyricLine>
        {
            new(0, "不管多少次 都是重复逝去"),
            new(30000, "不管多少次 都是重复逝去"),
            new(70000, "最差劲了 反正都是圆滑处世"),
            new(100000, "把这份心情唱成歌"),
            new(165000, "只不过对那个没问题的谎"),
            new(176000, "你我已经不再迷惘"),
            new(179000, "所以啊"),
            new(182000, "妄想感傷代償連盟"),
            new(185000, "抱着爱和理想 高声呼喊"),
            // 3:07 所在行
            new(186800, "再挑戦•転生•テレポーテーション"),
            new(191000, "轮回千次 最后却无奈放弃"),
            new(194500, "伴随着那无尽的爱 起舞吧"),
        },
    };

    private static JsonElement News(params string[] titles)
    {
        var arr = new JsonArray();
        foreach (var title in titles)
        {
            arr.Add(new JsonObject
            {
                ["title"] = title,
                ["url"] = "https://example.com/news",
            });
        }
        return JsonSerializer.SerializeToElement(arr);
    }

    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static readonly JsonElement Weather = Json("""
        {"current":{"temperature":{"value":23},"weather":1,"feelsLike":{"value":24},"humidity":{"value":56}},
         "forecastDaily":{
           "weather":{"value":[{"from":1},{"from":2},{"from":3},{"from":61},{"from":80}]},
           "aqi":{"value":[28,35,42,39,31]},
           "temperature":{"value":[{"from":26,"to":17},{"from":25,"to":16},{"from":24,"to":15},
                                  {"from":22,"to":14},{"from":21,"to":13}]}},
         "forecastHourly":{
           "temperature":{"value":[18,19,20,22,23,23,21,20],"unit":"℃"},
           "weather":{"value":[{"day":1},{"day":1},{"day":2},{"day":2},{"day":3},{"day":3},{"day":61},{"day":61}]}}}
        """);
}
