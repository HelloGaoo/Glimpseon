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
using System.Text.Json.Nodes;
using Glimpseon.Core;
using Glimpseon.Core.Services;
using Xunit;

namespace Glimpseon.Tests;

public class CoreUtilityTests
{
    [Theory]
    [InlineData("never", 0)]
    [InlineData("5m", 300)]
    [InlineData("10m", 600)]
    [InlineData(" 1h ", 3600)]
    [InlineData("5 分钟", 300)]
    [InlineData("30分钟", 1800)]
    [InlineData("24h", 86400)]
    [InlineData("unknown", 0)]
    [InlineData("", 0)]
    public void ParseInterval_MapsKnownKeys(string input, int expected)
    {
        Assert.Equal(expected, AppUtils.ParseInterval(input));
    }

    [Fact]
    public void LrcParser_ParsesMultiTagsAndScalesFraction()
    {
        var lrc = string.Join("\n",
            "[ti:Test Song]",
            "[00:12.00][01:05.50]副歌",
            "[00:05.5]前奏",
            "[00:07.05]主歌",
            "[00:01.123]尾声?",
            "[ar:Artist]");

        var lines = LrcParser.ParseLrc(lrc);

        Assert.Equal(5, lines.Count);
        Assert.Equal(new LyricLine(1123, "尾声?"), lines[0]);
        Assert.Equal(new LyricLine(5500, "前奏"), lines[1]);
        Assert.Equal(new LyricLine(7050, "主歌"), lines[2]);
        Assert.Equal(new LyricLine(12000, "副歌"), lines[3]);
        Assert.Equal(new LyricLine(65500, "副歌"), lines[4]);
    }

    [Fact]
    public void LrcParser_MultiTagLineExpandsToAllTimes()
    {
        var lines = LrcParser.ParseLrc("[00:10.00][00:20.00][01:00.250]重复");
        Assert.Equal(3, lines.Count);
        Assert.Equal([10000L, 20000L, 60250L], lines.Select(l => l.TimeMs).ToArray());
        Assert.All(lines, l => Assert.Equal("重复", l.Text));
    }

    [Fact]
    public void Lyrics_GetLineAtTime_Boundaries()
    {
        var lyrics = new Lyrics
        {
            Lines = [new LyricLine(1000, "a"), new LyricLine(3000, "b"), new LyricLine(5000, "c")],
        };

        Assert.Equal(0, lyrics.GetLineAtTime(0).Index);
        Assert.Equal("a", lyrics.GetLineAtTime(0).Line!.Text);
        Assert.Equal("a", lyrics.GetLineAtTime(2999).Line!.Text);
        Assert.Equal("b", lyrics.GetLineAtTime(3000).Line!.Text);
        Assert.Equal("c", lyrics.GetLineAtTime(99999).Line!.Text);
        Assert.Equal(2, lyrics.GetLineAtTime(99999).Index);

        var empty = new Lyrics();
        Assert.Equal((null, -1), empty.GetLineAtTime(1000));
    }

    [Fact]
    public void GridLayout_LandscapeAndPortrait_KeepOrderingAndBounds()
    {
        var settings = new GridSettings { ShortSideCells = 6, GapRatio = 0.12, InsetPercent = 5 };

        var landscape = GridLayoutService.CalculateGridMetrics(1920, 1080, settings);
        Assert.Equal(6, landscape.RowCount);
        Assert.Equal(10, landscape.ColumnCount);
        Assert.True(landscape.CellSize > 0);
        Assert.Equal(landscape.CellSize * 0.12, landscape.GapPx, 6);
        Assert.Equal(9.0, landscape.EdgeInsetPx, 6);
        Assert.True(landscape.GridWidthPx <= 1920 - landscape.EdgeInsetPx * 2 + 0.001);
        Assert.Equal(1080 - landscape.EdgeInsetPx * 2, landscape.GridHeightPx, 6);

        var portrait = GridLayoutService.CalculateGridMetrics(1080, 1920, settings);
        Assert.Equal(6, portrait.ColumnCount);
        Assert.Equal(10, portrait.RowCount);
        Assert.Equal(1080 - portrait.EdgeInsetPx * 2, portrait.GridWidthPx, 6);
        Assert.True(portrait.GridHeightPx <= 1920 - portrait.EdgeInsetPx * 2 + 0.001);

        var square = GridLayoutService.CalculateGridMetrics(1000, 1000, new GridSettings { ShortSideCells = 4, GapRatio = 0, InsetPercent = 0 });
        Assert.Equal(4, square.RowCount);
        Assert.Equal(4, square.ColumnCount);
        Assert.Equal(0, square.GapPx);
        Assert.Equal(1000, square.GridWidthPx, 6);
    }

    [Fact]
    public void GridLayout_DegenerateInputs_ReturnDefaults()
    {
        var settings = new GridSettings();
        Assert.Equal(0, GridLayoutService.CalculateGridMetrics(0, 1080, settings).CellSize);
        Assert.Equal(0, GridLayoutService.CalculateGridMetrics(1920, 1, settings).CellSize);
    }

    [Theory]
    [InlineData(7, 3, 1)]
    [InlineData(-1, 3, 2)]
    [InlineData(-3, 3, 0)]
    [InlineData(-4, 5, 1)]
    [InlineData(0, 2, 0)]
    public void EuclidMod_AlwaysNonNegative(int x, int m, int expected)
    {
        Assert.Equal(expected, ScheduleRules.EuclidMod(x, m));
    }

    [Theory]
    [InlineData(2026, 9, 1, 2026)]
    [InlineData(2026, 8, 31, 2025)]
    [InlineData(2026, 1, 5, 2025)]
    [InlineData(2026, 12, 20, 2026)]
    public void DefaultWeekStart_UsesSeptemberCutoff(int y, int m, int d, int expectedYear)
    {
        Assert.Equal(new DateOnly(expectedYear, 9, 1), ScheduleRules.DefaultWeekStart(new DateOnly(y, m, d)));
    }

    [Fact]
    public void ParseWeekStart_AlignsToMonday()
    {
        // 2026-09-02 周三 → 2026-08-31 周一
        Assert.Equal(new DateOnly(2026, 8, 31), ScheduleRules.ParseWeekStart("2026-09-02"));
        Assert.Equal(new DateOnly(2026, 9, 7), ScheduleRules.ParseWeekStart("2026-09-07"));
        Assert.Equal(new DateOnly(2026, 9, 7), ScheduleRules.ParseWeekStart("2026-09-13"));
        Assert.Null(ScheduleRules.ParseWeekStart("not-a-date"));
    }

    [Fact]
    public void WeekNumberAndElapsedWeeks_HandleBeforeStart()
    {
        const string weekStart = "2026-09-07";
        Assert.Equal(1, ScheduleRules.GetWeekNumber(new DateOnly(2026, 9, 7), weekStart));
        Assert.Equal(1, ScheduleRules.GetWeekNumber(new DateOnly(2026, 9, 13), weekStart));
        Assert.Equal(2, ScheduleRules.GetWeekNumber(new DateOnly(2026, 9, 14), weekStart));
        Assert.Equal(0, ScheduleRules.GetWeekNumber(new DateOnly(2026, 8, 31), weekStart));
        Assert.Equal(-1, ScheduleRules.ElapsedWeeks(new DateOnly(2026, 8, 31), new DateOnly(2026, 9, 7)));
        Assert.Equal(-2, ScheduleRules.ElapsedWeeks(new DateOnly(2026, 8, 24), new DateOnly(2026, 9, 7)));
        Assert.Null(ScheduleRules.GetWeekNumber(new DateOnly(2026, 9, 7), "bad"));
    }

    [Fact]
    public void RotationPosition_CyclesAndRespectsOffsets()
    {
        const string weekStart = "2026-09-07";
        var w1 = new DateOnly(2026, 9, 7);
        var w2 = new DateOnly(2026, 9, 14);
        var w3 = new DateOnly(2026, 9, 21);

        Assert.Equal(1, ScheduleRules.RotationPosition(w1, weekStart, 2));
        Assert.Equal(2, ScheduleRules.RotationPosition(w2, weekStart, 2));
        Assert.Equal(1, ScheduleRules.RotationPosition(w3, weekStart, 2));

        // offset 表索引=周期 仅 2 生效
        var offsets = new List<int> { 0, 5, 1, 0 };
        Assert.Equal(2, ScheduleRules.RotationPosition(w1, weekStart, 2, offsets));
        Assert.Equal(1, ScheduleRules.RotationPosition(w2, weekStart, 2, offsets));
        Assert.Equal(1, ScheduleRules.RotationPosition(w1, weekStart, 3, offsets));

        // 开学前日期 欧几里得取模
        Assert.Equal(2, ScheduleRules.RotationPosition(new DateOnly(2026, 8, 31), weekStart, 2));
        Assert.Equal(0, ScheduleRules.RotationPosition(w1, weekStart, 0));
        Assert.Equal(0, ScheduleRules.RotationPosition(w1, "bad", 2));
    }

    private static (ScheduleProfile Master, TimetableDoc Timetable, SubjectDoc Subject) BuildSample()
    {
        var timetable = new TimetableDoc { Name = "时间表-1" };
        timetable.Periods.Add(new JsonObject { ["id"] = "p1", ["type"] = "上课", ["start"] = "08:00", ["end"] = "08:40" });
        timetable.Periods.Add(new JsonObject { ["id"] = "b1", ["type"] = "课间", ["start"] = "08:40", ["end"] = "08:50", ["name"] = "眼保健操" });
        timetable.Periods.Add(new JsonObject { ["id"] = "p2", ["type"] = "上课", ["start"] = "08:50", ["end"] = "09:30" });
        timetable.Periods.Add(new JsonObject { ["id"] = "p3", ["type"] = "上课", ["start"] = "09:40", ["end"] = "10:20", ["defaultSubject"] = "s2" });

        var subject = new SubjectDoc { Name = "学科-1" };
        subject.Rows.Add(new JsonObject { ["id"] = "s1", ["name"] = "数学", ["short"] = "数", ["teacher"] = "张" });
        subject.Rows.Add(new JsonObject { ["id"] = "s2", ["name"] = "语文", ["short"] = "语", ["teacher"] = "李" });

        var master = new ScheduleProfile
        {
            Name = "总档案-1",
            Timetable = "时间表-1",
            Course = "课表-1",
            Subject = "学科-1",
            WeekStart = "2026-09-07",
            Plans = ["课表-1"],
        };
        return (master, timetable, subject);
    }

    private static CourseDoc BuildCourse()
    {
        var course = new CourseDoc { Name = "课表-1", Timetable = "时间表-1" };
        course.SetCell("p1", "monday", "s1");
        course.SetCell("p2", "monday", "s1");
        course.SetDisabled("p2", "monday", true);
        return course;
    }

    [Fact]
    public void TimetableResolver_BuildWeek_MapsPlanCellsBreaksAndDisabled()
    {
        var (master, timetable, subject) = BuildSample();
        var course = BuildCourse();

        var week = TimetableResolver.BuildWeek(
            master,
            new DateOnly(2026, 9, 9), // 周三 所在周周一 09-07
            subject,
            timetable,
            name => name == "课表-1" ? course : null);

        Assert.Equal(new DateOnly(2026, 9, 7), week.Monday);
        Assert.Equal(1, week.WeekNumber);
        Assert.Equal(7, week.Days.Count);
        Assert.Equal(4, week.Periods.Count);

        var monday = week.Days[0];
        Assert.Equal("monday", monday.DayKey);
        Assert.Equal("课表-1", monday.PlanName);
        Assert.True(monday.HasPlan);
        Assert.False(monday.IsWholeDay);

        var p1 = monday.CellOf("p1")!;
        Assert.Equal("s1", p1.SubjectId);
        Assert.Equal("数学", p1.SubjectName);
        Assert.True(p1.Enabled);
        Assert.Equal("", p1.Badge);

        var b1 = monday.CellOf("b1")!;
        Assert.True(b1.IsBreak);
        Assert.Equal("眼保健操", b1.BreakName);

        var p2 = monday.CellOf("p2")!;
        Assert.False(p2.Enabled);
        Assert.Equal("数学", p2.SubjectName);

        // 未排课 用时段默认科目
        var p3 = monday.CellOf("p3")!;
        Assert.Equal("s2", p3.SubjectId);
        Assert.Equal("语文", p3.SubjectName);
    }

    [Fact]
    public void TimetableResolver_BuildDay_OverrideAndPatches()
    {
        var (master, timetable, subject) = BuildSample();
        var course = BuildCourse();
        var monday = new DateOnly(2026, 9, 7);
        CourseDoc? Loader(string name) => name == "课表-1" ? course : null;

        // 整日假期
        master.Overrides.Add(new JsonObject
        {
            ["kind"] = "holiday",
            ["name"] = "校庆",
            ["start"] = "2026-09-08",
            ["end"] = "2026-09-08",
        });
        var holiday = TimetableResolver.BuildDay(master, new DateOnly(2026, 9, 8), subject, timetable, Loader);
        Assert.True(holiday.IsWholeDay);
        Assert.Equal("holiday", holiday.WholeDayKind);
        Assert.Equal("校庆", holiday.WholeDayName);
        Assert.All(holiday.Cells.Where(c => !c.IsBreak), c => Assert.Equal("holiday", c.Badge));

        // 单节补丁 时间漂移标记 check
        master.Patches.Add(new JsonObject
        {
            ["date"] = "2026-09-07",
            ["period"] = 0,
            ["subjectId"] = "s2",
            ["expectStart"] = "07:59",
            ["room"] = "101",
        });
        master.Patches.Add(new JsonObject
        {
            ["date"] = "2026-09-07",
            ["periodId"] = "p2",
            ["subjectId"] = "s2",
            ["expectStart"] = "08:50",
        });
        var patched = TimetableResolver.BuildDay(master, monday, subject, timetable, Loader);
        var p1 = patched.CellOf("p1")!;
        Assert.Equal("check", p1.Badge);
        Assert.Equal("数学", p1.SubjectName);
        var p2 = patched.CellOf("p2")!;
        Assert.Equal("patch", p2.Badge);
        Assert.Equal("s2", p2.SubjectId);
        Assert.Equal("语文", p2.SubjectName);

        // 整日考试覆盖计划
        master.Overrides.Add(new JsonObject
        {
            ["kind"] = "exam",
            ["name"] = "期中考试",
            ["start"] = "2026-09-09",
            ["end"] = "2026-09-09",
        });
        var exam = TimetableResolver.BuildDay(master, new DateOnly(2026, 9, 9), subject, timetable, Loader);
        Assert.True(exam.IsWholeDay);
        Assert.Equal("期中考试", exam.WholeDayName);
        Assert.All(exam.Cells.Where(c => !c.IsBreak), c => Assert.Equal("exam", c.Badge));
    }

    [Fact]
    public void ToMinutes_ParsesClockStrings()
    {
        Assert.Equal(8 * 60, TimetableResolver.ToMinutes("08:00"));
        Assert.Equal(9 * 60 + 30, TimetableResolver.ToMinutes("9:30"));
        Assert.Equal(0, TimetableResolver.ToMinutes(""));
        Assert.Equal(0, TimetableResolver.ToMinutes("bad"));
    }

    [Fact]
    public void Config_SelfCheckAll_HasNoRoundTripFailures()
    {
        var failures = Config.SelfCheckAll();
        Assert.Empty(failures);
    }

    [Fact]
    public void ConfigItem_ClampsRangeAndFallsBackOnInvalidOption()
    {
        var ranged = new ConfigItem<int>("TestGroup", "Ranged_" + Guid.NewGuid().ToString("N"), 5, min: 1, max: 10);
        ranged.Value = 99;
        Assert.Equal(10, ranged.Value);
        ranged.Value = -3;
        Assert.Equal(1, ranged.Value);
        ranged.Value = 7;
        Assert.Equal(7, ranged.Value);

        var options = new ConfigItem<string>("TestGroup", "Options_" + Guid.NewGuid().ToString("N"), "a", options: ["a", "b"]);
        options.Value = "b";
        Assert.Equal("b", options.Value);
        options.Value = "zzz";
        Assert.Equal("a", options.Value);
    }

    [Fact]
    public void ConfigItem_SerializesAndReloadsThroughJson()
    {
        var group = "TestGroup_" + Guid.NewGuid().ToString("N");
        var item = new ConfigItem<double>(group, "Ratio", 0.5, min: 0, max: 1);
        item.Value = 2.5;
        Assert.Equal(1, item.Value);

        var root = new JsonObject();
        ((IConfigItem)item).WriteTo(root);
        Assert.Equal(1, root[group]!["Ratio"]!.GetValue<double>());

        var copy = new ConfigItem<double>(group, "Ratio", 0.5, min: 0, max: 1);
        ((IConfigItem)copy).LoadFrom(root);
        Assert.Equal(1, copy.Value);
    }
}
