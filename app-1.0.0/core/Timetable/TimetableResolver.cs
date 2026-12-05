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

// 课表投影
using System.Text.Json.Nodes;

namespace Glimpseon.Core;

/// <summary>时段投影</summary>
public sealed record TimetablePeriod(
    string Id,
    string Type,
    string Start,
    string End,
    string Name,
    bool IsBreak,
    bool HideDefault,
    string DefaultSubjectId);

/// <summary>单元格投影</summary>
public sealed record TimetableCell(
    string PeriodId,
    string SubjectId,
    string SubjectName,
    bool IsBreak,
    string BreakName,
    string Badge,
    bool IsCurrent,
    bool Enabled);

/// <summary>单日投影</summary>
public sealed class DayPlanView
{
    public DateOnly Date { get; init; }
    public string DayKey { get; init; } = "";
    public string PlanName { get; init; } = "";
    public string PlanLabel { get; init; } = "";
    public bool HasPlan { get; init; }
    public bool IsWholeDay { get; init; }
    public string WholeDayName { get; init; } = "";
    public string WholeDayKind { get; init; } = "";
    public List<TimetablePeriod> Periods { get; init; } = new();
    public List<TimetableCell> Cells { get; init; } = new();

    public TimetableCell? CellOf(string periodId) =>
        Cells.FirstOrDefault(x => x.PeriodId == periodId);
}

/// <summary>周投影</summary>
public sealed class WeekPlanView
{
    public DateOnly Monday { get; init; }
    public int? WeekNumber { get; init; }
    public string? Parity { get; init; }
    public List<DayPlanView> Days { get; init; } = new();
    public List<TimetablePeriod> Periods { get; init; } = new();
}

/// <summary>日期解析</summary>
public static class TimetableResolver
{
    public static readonly string[] DayOrder =
        ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];

    public static DateOnly MondayOf(DateOnly date) =>
        date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    public static string DayKey(DateOnly date) => DayOrder[(int)date.DayOfWeek];

    public static Func<string, CourseDoc?> CacheLoader(Dictionary<string, CourseDoc> cache) =>
        name =>
        {
            if (name.Length == 0)
            {
                return null;
            }
            if (!cache.TryGetValue(name, out var doc))
            {
                var path = ScheduleStore.SubPath("course", name);
                if (!File.Exists(path))
                {
                    return null;
                }
                doc = CourseDoc.Load(path);
                cache[name] = doc;
            }
            return doc;
        };

    public static WeekPlanView BuildWeek(
        ScheduleProfile master,
        DateOnly baseDate,
        SubjectDoc subject,
        TimetableDoc? defaultTimetable = null,
        Func<string, CourseDoc?>? loader = null)
    {
        var monday = MondayOf(baseDate);
        loader ??= CacheLoader([]);
        var timetables = new Dictionary<string, TimetableDoc>();
        if (defaultTimetable is not null && master.Timetable.Length > 0)
        {
            timetables[master.Timetable] = defaultTimetable;
        }
        TimetableDoc LoadTimetable(string name)
        {
            if (name.Length == 0)
            {
                return defaultTimetable ?? new TimetableDoc();
            }
            if (!timetables.TryGetValue(name, out var doc))
            {
                doc = TimetableDoc.LoadOrDefault(name);
                timetables[name] = doc;
            }
            return doc;
        }

        var days = new List<DayPlanView>();
        for (var i = 0; i < 7; i++)
        {
            var date = monday.AddDays(i);
            days.Add(BuildDay(master, date, subject, LoadTimetable, loader));
        }
        var periods = days.SelectMany(x => x.Periods)
            .GroupBy(x => x.Id)
            .Select(x => x.First())
            .OrderBy(x => x.Start, StringComparer.Ordinal)
            .ToList();
        return new WeekPlanView
        {
            Monday = monday,
            WeekNumber = ScheduleRules.GetWeekNumber(monday, master.WeekStart),
            Parity = ScheduleRules.WeekParity(master, monday),
            Days = days,
            Periods = periods,
        };
    }

    public static DayPlanView BuildDay(
        ScheduleProfile master,
        DateOnly date,
        SubjectDoc subject,
        TimetableDoc? defaultTimetable = null,
        Func<string, CourseDoc?>? loader = null)
    {
        var cache = new Dictionary<string, CourseDoc>();
        loader ??= CacheLoader(cache);
        var timetables = new Dictionary<string, TimetableDoc>();
        if (defaultTimetable is not null && master.Timetable.Length > 0)
        {
            timetables[master.Timetable] = defaultTimetable;
        }
        TimetableDoc LoadTimetable(string name)
        {
            if (name.Length == 0)
            {
                return defaultTimetable ?? new TimetableDoc();
            }
            if (!timetables.TryGetValue(name, out var doc))
            {
                doc = TimetableDoc.LoadOrDefault(name);
                timetables[name] = doc;
            }
            return doc;
        }
        return BuildDay(master, date, subject, LoadTimetable, loader);
    }

    private static DayPlanView BuildDay(
        ScheduleProfile master,
        DateOnly date,
        SubjectDoc subject,
        Func<string, TimetableDoc> timetableLoader,
        Func<string, CourseDoc?> loader)
    {
        var dayKey = DayKey(date);
        var overrideInfo = ScheduleRules.ResolveOverride(master, date);
        var planName = "";
        if (overrideInfo is { Kind: "plan" })
        {
            planName = overrideInfo.CourseName;
        }
        else
        {
            planName = ScheduleRules.ResolvePlanName(master, date, loader) ?? "";
        }
        var plan = planName.Length > 0 ? loader(planName) : null;
        var timetableName = plan is { Timetable.Length: > 0 } ? plan.Timetable : master.Timetable;
        var timetable = timetableLoader(timetableName);
        var periods = new List<TimetablePeriod>();
        var cells = new List<TimetableCell>();
        var now = AppUtils.PreciseNow();
        var nowMin = now.Hour * 60 + now.Minute;
        var isToday = DateOnly.FromDateTime(now) == date;
        var patches = ScheduleRules.ResolvePatches(master, date, timetable, subject);
        var wholeDay = overrideInfo is not null && overrideInfo.Kind is "exam" or "holiday";
        foreach (var period in timetable.AllPeriods())
        {
            var type = TimetableDoc.PeriodType(period.Period);
            var isBreak = type is "课间" or "活动";
            var start = TimetableDoc.PeriodStart(period.Period);
            var end = TimetableDoc.PeriodEnd(period.Period);
            var view = new TimetablePeriod(
                period.Id,
                type,
                start,
                end,
                TimetableDoc.PeriodName(period.Period),
                isBreak,
                TimetableDoc.HideDefault(period.Period),
                TimetableDoc.DefaultSubjectId(period.Period));
            periods.Add(view);
            if (isBreak)
            {
                var breakName = view.Name.Length > 0 ? view.Name : type;
                cells.Add(new TimetableCell(
                    period.Id,
                    "",
                    "",
                    true,
                    breakName,
                    "",
                    isToday && InRange(nowMin, start, end),
                    true));
                continue;
            }
            if (wholeDay)
            {
                cells.Add(new TimetableCell(
                    period.Id,
                    "",
                    overrideInfo!.Name,
                    false,
                    "",
                    overrideInfo.Kind == "exam" ? ScheduleMark.Exam : ScheduleMark.Holiday,
                    isToday && InRange(nowMin, start, end),
                    true));
                continue;
            }
            var subjectId = plan?.GetCell(period.Id, dayKey) ?? "";
            if (subjectId.Length == 0)
            {
                subjectId = TimetableDoc.DefaultSubjectId(period.Period);
            }
            var subjectName = subject.NameOf(subjectId);
            var badge = "";
            var patch = patches.FirstOrDefault(x => x.PeriodId == period.Id);
            if (patch is not null)
            {
                if (patch.NeedsCheck)
                {
                    badge = ScheduleMark.Check;
                }
                else
                {
                    subjectId = patch.SubjectId;
                    subjectName = patch.SubjectName;
                    badge = ScheduleMark.Patch;
                }
            }
            cells.Add(new TimetableCell(
                period.Id,
                subjectId,
                subjectName,
                false,
                "",
                badge,
                isToday && InRange(nowMin, start, end),
                plan is null || !plan.IsDisabled(period.Id, dayKey)));
        }
        return new DayPlanView
        {
            Date = date,
            DayKey = dayKey,
            PlanName = planName,
            PlanLabel = plan?.RuleLabel() ??
                        AppUtils.Tr(wholeDay ? $"schedule.day_mode_{overrideInfo!.Kind}" : "schedule.no_plan"),
            HasPlan = plan is not null,
            IsWholeDay = wholeDay,
            WholeDayName = wholeDay ? overrideInfo!.Name : "",
            WholeDayKind = wholeDay ? overrideInfo!.Kind : "",
            Periods = periods,
            Cells = cells,
        };
    }

    private static bool InRange(int nowMin, string start, string end)
    {
        var startMin = ToMinutes(start);
        var endMin = ToMinutes(end);
        return nowMin >= startMin && nowMin < endMin;
    }

    public static int ToMinutes(string time)
    {
        var parts = time.Split(':');
        return int.TryParse(parts[0], out var h) && int.TryParse(parts.Length > 1 ? parts[1] : "", out var m)
            ? h * 60 + m
            : 0;
    }

}
