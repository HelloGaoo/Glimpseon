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

// 课程表总档案与分档案
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Glimpseon.Core;

/// <summary>时间表时段引用</summary>
public sealed record PeriodRef(int Index, string Id, JsonObject Period);

/// <summary>时间表分档案</summary>
public sealed class TimetableDoc
{
    public string Name { get; set; } = "时间表-1";
    public int DefaultClassDuration { get; set; } = 40;
    public int DefaultBreakDuration { get; set; } = 10;
    // periods: [{id,type,start,end,name?,fixed?,defaultSubject?,hideDefault?}]
    public List<JsonObject> Periods { get; set; } = new();

    public JsonObject ToJson()
    {
        var periods = new JsonArray();
        foreach (var p in Periods)
        {
            periods.Add(p.DeepClone());
        }
        return new JsonObject
        {
            ["name"] = Name,
            ["defaultClassDuration"] = DefaultClassDuration,
            ["defaultBreakDuration"] = DefaultBreakDuration,
            ["periods"] = periods,
        };
    }

    public static TimetableDoc FromJson(JsonObject obj)
    {
        var doc = new TimetableDoc
        {
            Name = obj["name"]?.GetValue<string>() ?? "时间表-1",
            DefaultClassDuration = obj["defaultClassDuration"]?.GetValue<int>() ?? 40,
            DefaultBreakDuration = obj["defaultBreakDuration"]?.GetValue<int>() ?? 10,
        };
        if (obj["periods"] is JsonArray periods)
        {
            foreach (var p in periods)
            {
                if (p is JsonObject po)
                {
                    doc.Periods.Add((JsonObject)po.DeepClone());
                }
            }
        }
        return doc;
    }

    public void Save(string? filepath = null)
    {
        filepath ??= ScheduleStore.SubPath("timetable", Name);
        ScheduleStore.WriteJson(filepath, ToJson());
    }

    public static TimetableDoc Load(string filepath) =>
        FromJson(JsonNode.Parse(File.ReadAllText(filepath))!.AsObject());

    public static TimetableDoc LoadOrDefault(string name)
    {
        var path = ScheduleStore.SubPath("timetable", name);
        if (!File.Exists(path))
        {
            return new TimetableDoc { Name = name };
        }
        var doc = Load(path);
        if (doc.EnsureIds())
        {
            doc.Save();
        }
        return doc;
    }

    public void AddPeriod(string periodType, string start, string end)
    {
        var period = new JsonObject
        {
            ["id"] = NewId(),
            ["type"] = periodType,
            ["start"] = start,
            ["end"] = end,
        };
        Periods.Add(period);
        Log.Debug($"[时间表] 添加时段: {periodType} {start}-{end} id={period["id"]}");
    }

    public void RemovePeriod(int index)
    {
        if (index < 0 || index >= Periods.Count)
        {
            Log.Warning($"[时间表] 移除时段失败: 索引越界 {index}");
            return;
        }
        Periods.RemoveAt(index);
        Log.Debug($"[时间表] 移除时段: index={index} 剩余{Periods.Count}个");
    }

    public string GetNextStartTime() =>
        Periods.Count == 0 ? "08:00" : Periods[^1]["end"]?.GetValue<string>() ?? "08:00";

    public int PeriodCount() => Periods.Count;

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>补时段ID</summary>
    public bool EnsureIds()
    {
        var changed = false;
        foreach (var period in Periods)
        {
            var id = period["id"]?.GetValue<string>() ?? "";
            if (id.Length == 0)
            {
                period["id"] = NewId();
                changed = true;
            }
        }
        return changed;
    }

    public string IdAt(int index) =>
        index >= 0 && index < Periods.Count
            ? Periods[index]["id"]?.GetValue<string>() ?? ""
            : "";

    public int IndexOfId(string id)
    {
        if (id.Length == 0)
        {
            return -1;
        }
        for (var i = 0; i < Periods.Count; i++)
        {
            if ((Periods[i]["id"]?.GetValue<string>() ?? "") == id)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>非课间非活动时段</summary>
    public List<PeriodRef> ClassPeriods()
    {
        var list = new List<PeriodRef>();
        for (var i = 0; i < Periods.Count; i++)
        {
            var type = Periods[i]["type"]?.GetValue<string>() ?? "上课";
            if (type is "课间" or "活动")
            {
                continue;
            }
            list.Add(new PeriodRef(i, IdAt(i), Periods[i]));
        }
        return list;
    }

    public List<PeriodRef> AllPeriods()
    {
        var list = new List<PeriodRef>();
        for (var i = 0; i < Periods.Count; i++)
        {
            list.Add(new PeriodRef(i, IdAt(i), Periods[i]));
        }
        return list;
    }

    public static string PeriodType(JsonObject period) => period["type"]?.GetValue<string>() ?? "上课";

    public static string PeriodStart(JsonObject period) => period["start"]?.GetValue<string>() ?? "08:00";

    public static string PeriodEnd(JsonObject period) => period["end"]?.GetValue<string>() ?? "08:40";

    public static string PeriodName(JsonObject period) => period["name"]?.GetValue<string>() ?? "";

    public static bool IsFixed(JsonObject period) => period["fixed"]?.GetValue<bool>() == true;

    public static string DefaultSubjectId(JsonObject period) =>
        period["defaultSubject"]?.GetValue<string>() ?? "";

    public static bool HideDefault(JsonObject period) =>
        period["hideDefault"]?.GetValue<bool>() == true;
}

/// <summary>课表计划档案 时段ID>星期>科目ID</summary>
public sealed class CourseDoc
{
    public string Name { get; set; } = "课表-1";
    public string Timetable { get; set; } = "";
    public JsonObject Rule { get; set; } = NewRule();
    public List<string> Disabled { get; set; } = new();
    public Dictionary<string, JsonObject> Courses { get; set; } = new();

    public static JsonObject NewRule() => new()
    {
        ["weekday"] = -1,
        ["weekDiv"] = 0,
        ["weekTotal"] = 0,
    };

    public int Weekday => Rule["weekday"]?.GetValue<int>() ?? -1;

    public int WeekDiv => Rule["weekDiv"]?.GetValue<int>() ?? 0;

    public int WeekTotal => Rule["weekTotal"]?.GetValue<int>() ?? 0;

    public JsonObject ToJson()
    {
        var courses = new JsonObject();
        foreach (var (key, value) in Courses)
        {
            courses[key] = value.DeepClone();
        }
        var disabled = new JsonArray();
        foreach (var cell in Disabled)
        {
            disabled.Add(cell);
        }
        return new JsonObject
        {
            ["name"] = Name,
            ["timetable"] = Timetable,
            ["rule"] = Rule.DeepClone(),
            ["courses"] = courses,
            ["disabled"] = disabled,
        };
    }

    public static CourseDoc FromJson(JsonObject obj)
    {
        var doc = new CourseDoc
        {
            Name = obj["name"]?.GetValue<string>() ?? "课表-1",
            Timetable = obj["timetable"]?.GetValue<string>() ?? "",
        };
        if (obj["rule"] is JsonObject rule)
        {
            doc.Rule = (JsonObject)rule.DeepClone();
        }
        if (obj["courses"] is JsonObject courses)
        {
            foreach (var (key, value) in courses)
            {
                if (value is JsonObject vo)
                {
                    doc.Courses[key] = (JsonObject)vo.DeepClone();
                }
            }
        }
        if (obj["disabled"] is JsonArray disabled)
        {
            foreach (var node in disabled)
            {
                var cell = node?.GetValue<string>() ?? "";
                if (cell.Length > 0)
                {
                    doc.Disabled.Add(cell);
                }
            }
        }
        return doc;
    }

    public void Save(string? filepath = null)
    {
        filepath ??= ScheduleStore.SubPath("course", Name);
        ScheduleStore.WriteJson(filepath, ToJson());
    }

    public static CourseDoc Load(string filepath) =>
        FromJson(JsonNode.Parse(File.ReadAllText(filepath))!.AsObject());

    public static CourseDoc LoadOrDefault(string name)
    {
        var path = ScheduleStore.SubPath("course", name);
        return File.Exists(path) ? Load(path) : new CourseDoc { Name = name };
    }

    public string GetCell(string periodId, string day) =>
        periodId.Length > 0 && Courses.TryGetValue(periodId, out var c)
            ? c[day]?.GetValue<string>() ?? ""
            : "";

    public void SetCell(string periodId, string day, string value)
    {
        if (periodId.Length == 0)
        {
            return;
        }
        if (!Courses.TryGetValue(periodId, out var row))
        {
            row = new JsonObject();
            Courses[periodId] = row;
        }
        row[day] = value;
    }

    public bool IsDisabled(string periodId, string day) =>
        Disabled.Contains(CellKey(periodId, day));

    public void SetDisabled(string periodId, string day, bool disabled)
    {
        var key = CellKey(periodId, day);
        Disabled.Remove(key);
        if (disabled)
        {
            Disabled.Add(key);
        }
    }

    public static string CellKey(string periodId, string day) => $"{periodId}|{day}";

    public void RemovePeriod(string periodId)
    {
        Courses.Remove(periodId);
        Disabled.RemoveAll(x => x.StartsWith(periodId + "|", StringComparison.Ordinal));
    }

    public bool MatchesDate(ScheduleProfile profile, DateOnly date)
    {
        var weekday = Weekday;
        if (weekday >= 0 && weekday != (int)date.DayOfWeek)
        {
            return false;
        }
        if (WeekTotal > 0 && WeekDiv > 0)
        {
            if (ScheduleRules.ParseWeekStart(profile.WeekStart) is null)
            {
                return false;
            }
            return ScheduleRules.RotationPosition(date, profile.WeekStart, WeekTotal, profile.WeekOffsets) == WeekDiv;
        }
        return true;
    }

    public string RuleLabel()
    {
        var hasRotation = WeekTotal >= 2 && WeekDiv >= 1;
        var dayLabel = Weekday is >= 0 and <= 6
            ? AppUtils.Tr(AppUtils.WeekdayKey((DayOfWeek)Weekday))
            : AppUtils.Tr("schedule.plan_all_week");
        if (!hasRotation)
        {
            return Weekday < 0 ? dayLabel : $"{dayLabel} · {AppUtils.Tr("schedule.plan_week_every")}";
        }
        var rotation = WeekTotal == 2
            ? AppUtils.Tr(WeekDiv == 1 ? "schedule.week_mode_single" : "schedule.week_mode_double")
            : AppUtils.Tr("schedule.week_rotation_short", ("div", WeekDiv), ("total", WeekTotal));
        return $"{dayLabel} · {rotation}";
    }

    /// <summary>索引转ID</summary>
    public bool MigrateCells(TimetableDoc timetable, SubjectDoc subject)
    {
        var changed = false;
        var indexToId = new Dictionary<int, string>();
        for (var i = 0; i < timetable.Periods.Count; i++)
        {
            indexToId[i] = timetable.IdAt(i);
        }
        var migrated = new Dictionary<string, JsonObject>();
        foreach (var (key, row) in Courses)
        {
            var periodId = key;
            if (timetable.IndexOfId(key) < 0 && int.TryParse(key, out var index) &&
                indexToId.TryGetValue(index, out var mapped))
            {
                periodId = mapped;
                changed = true;
            }
            if (timetable.IndexOfId(periodId) < 0)
            {
                continue;
            }
            if (!migrated.TryGetValue(periodId, out var target))
            {
                target = new JsonObject();
                migrated[periodId] = target;
            }
            foreach (var (day, value) in row)
            {
                var raw = value?.GetValue<string>() ?? "";
                if (raw.Length == 0)
                {
                    target[day] = "";
                    continue;
                }
                var subjectId = subject.ResolveId(raw);
                if (subjectId != raw)
                {
                    changed = true;
                }
                target[day] = subjectId;
            }
        }
        if (changed || migrated.Count != Courses.Count)
        {
            Courses = migrated;
            changed = true;
        }
        var fixedDisabled = new List<string>();
        foreach (var cell in Disabled)
        {
            var parts = cell.Split('|');
            if (parts.Length != 2)
            {
                continue;
            }
            var periodId = parts[0];
            if (timetable.IndexOfId(periodId) < 0 && int.TryParse(periodId, out var index) &&
                indexToId.TryGetValue(index, out var mapped))
            {
                periodId = mapped;
                changed = true;
            }
            fixedDisabled.Add($"{periodId}|{parts[1]}");
        }
        if (fixedDisabled.Count != Disabled.Count || !fixedDisabled.SequenceEqual(Disabled))
        {
            Disabled = fixedDisabled;
            changed = true;
        }
        return changed;
    }
}

/// <summary>值周表分档案 行={parity,weekday,group,name,role}</summary>
public sealed class DutyDoc
{
    public string Name { get; set; } = "值周表-1";
    public List<JsonObject> Rows { get; set; } = new();

    public JsonObject ToJson()
    {
        var rows = new JsonArray();
        foreach (var r in Rows)
        {
            rows.Add(r.DeepClone());
        }
        return new JsonObject
        {
            ["name"] = Name,
            ["rows"] = rows,
        };
    }

    public static DutyDoc FromJson(JsonObject obj)
    {
        var doc = new DutyDoc
        {
            Name = obj["name"]?.GetValue<string>() ?? "值周表-1",
        };
        if (obj["rows"] is JsonArray rows)
        {
            foreach (var r in rows)
            {
                if (r is JsonObject ro)
                {
                    doc.Rows.Add((JsonObject)ro.DeepClone());
                }
            }
        }
        return doc;
    }

    public void Save(string? filepath = null)
    {
        filepath ??= ScheduleStore.SubPath("duty", Name);
        ScheduleStore.WriteJson(filepath, ToJson());
    }

    public static DutyDoc Load(string filepath) =>
        FromJson(JsonNode.Parse(File.ReadAllText(filepath))!.AsObject());

    public static DutyDoc LoadOrDefault(string name)
    {
        var path = ScheduleStore.SubPath("duty", name);
        return File.Exists(path) ? Load(path) : new DutyDoc { Name = name };
    }

    public void AddRow(string parity = "单周", string weekday = "monday", string group = "", string name = "", string role = "") =>
        Rows.Add(new JsonObject { ["parity"] = parity, ["weekday"] = weekday, ["group"] = group, ["name"] = name, ["role"] = role });
}

/// <summary>花名册分档案 行={no,name}</summary>
public sealed class RosterDoc
{
    public string Name { get; set; } = "花名册-1";
    public List<JsonObject> Rows { get; set; } = new();

    public JsonObject ToJson()
    {
        var rows = new JsonArray();
        foreach (var r in Rows)
        {
            rows.Add(r.DeepClone());
        }
        return new JsonObject
        {
            ["name"] = Name,
            ["rows"] = rows,
        };
    }

    public static RosterDoc FromJson(JsonObject obj)
    {
        var doc = new RosterDoc
        {
            Name = obj["name"]?.GetValue<string>() ?? "花名册-1",
        };
        if (obj["rows"] is JsonArray rows)
        {
            foreach (var r in rows)
            {
                if (r is JsonObject ro)
                {
                    doc.Rows.Add((JsonObject)ro.DeepClone());
                }
            }
        }
        return doc;
    }

    public void Save(string? filepath = null)
    {
        filepath ??= ScheduleStore.SubPath("roster", Name);
        ScheduleStore.WriteJson(filepath, ToJson());
    }

    public static RosterDoc Load(string filepath) =>
        FromJson(JsonNode.Parse(File.ReadAllText(filepath))!.AsObject());

    public static RosterDoc LoadOrDefault(string name)
    {
        var path = ScheduleStore.SubPath("roster", name);
        return File.Exists(path) ? Load(path) : new RosterDoc { Name = name };
    }

    public void AddRow(string no = "", string name = "") =>
        Rows.Add(new JsonObject { ["no"] = no, ["name"] = name });

    public (string No, string Name) Entry(int idx) =>
        idx >= 0 && idx < Rows.Count
            ? (Rows[idx]["no"]?.GetValue<string>() ?? "", Rows[idx]["name"]?.GetValue<string>() ?? "")
            : ("", "");
}

/// <summary>学科分档案 行={id,name,short,teacher,outdoor,color}</summary>
public sealed class SubjectDoc
{
    public string Name { get; set; } = "学科-1";
    public List<JsonObject> Rows { get; set; } = new();

    public JsonObject ToJson()
    {
        var rows = new JsonArray();
        foreach (var r in Rows)
        {
            rows.Add(r.DeepClone());
        }
        return new JsonObject
        {
            ["name"] = Name,
            ["rows"] = rows,
        };
    }

    public static SubjectDoc FromJson(JsonObject obj)
    {
        var doc = new SubjectDoc
        {
            Name = obj["name"]?.GetValue<string>() ?? "学科-1",
        };
        if (obj["rows"] is JsonArray rows)
        {
            foreach (var r in rows)
            {
                if (r is JsonObject ro)
                {
                    doc.Rows.Add((JsonObject)ro.DeepClone());
                }
            }
        }
        return doc;
    }

    public void Save(string? filepath = null)
    {
        filepath ??= ScheduleStore.SubPath("subject", Name);
        ScheduleStore.WriteJson(filepath, ToJson());
    }

    public static SubjectDoc Load(string filepath) =>
        FromJson(JsonNode.Parse(File.ReadAllText(filepath))!.AsObject());

    public static SubjectDoc LoadOrDefault(string name)
    {
        var path = ScheduleStore.SubPath("subject", name);
        if (!File.Exists(path))
        {
            return new SubjectDoc { Name = name };
        }
        var doc = Load(path);
        if (doc.EnsureIds())
        {
            doc.Save();
        }
        return doc;
    }

    public void AddRow(string name = "", string shortName = "", string teacher = "", bool outdoor = false) =>
        Rows.Add(new JsonObject
        {
            ["id"] = TimetableDoc.NewId(),
            ["name"] = name,
            ["short"] = shortName,
            ["teacher"] = teacher,
            ["outdoor"] = outdoor,
        });
    /// <summary>补学科ID</summary>
    public bool EnsureIds()
    {
        var changed = false;
        foreach (var row in Rows)
        {
            var id = row["id"]?.GetValue<string>() ?? "";
            if (id.Length == 0)
            {
                row["id"] = TimetableDoc.NewId();
                changed = true;
            }
        }
        return changed;
    }

    public JsonObject? RowById(string id) =>
        Rows.FirstOrDefault(r => (r["id"]?.GetValue<string>() ?? "") == id);

    public JsonObject? RowByName(string name) =>
        Rows.FirstOrDefault(r => (r["name"]?.GetValue<string>() ?? "") == name);

    public string NameOf(string idOrName)
    {
        if (idOrName.Length == 0)
        {
            return "";
        }
        var byId = RowById(idOrName);
        if (byId is not null)
        {
            return byId["name"]?.GetValue<string>() ?? "";
        }
        var byName = RowByName(idOrName);
        return byName is not null ? idOrName : "?";
    }

    public string IdOfName(string name)
    {
        if (name.Length == 0)
        {
            return "";
        }
        var byName = RowByName(name);
        if (byName is not null)
        {
            var id = byName["id"]?.GetValue<string>() ?? "";
            if (id.Length == 0)
            {
                id = TimetableDoc.NewId();
                byName["id"] = id;
            }
            return id;
        }
        var row = new JsonObject
        {
            ["id"] = TimetableDoc.NewId(),
            ["name"] = name,
            ["short"] = name.Length > 0 ? name[..1] : "",
            ["teacher"] = "",
            ["outdoor"] = false,
        };
        Rows.Add(row);
        return row["id"]!.GetValue<string>();
    }

    public string ResolveId(string value)
    {
        if (value.Length == 0)
        {
            return "";
        }
        if (RowById(value) is not null)
        {
            return value;
        }
        return IdOfName(value);
    }

    public string TeacherOf(string idOrName)
    {
        var row = RowById(idOrName) ?? RowByName(idOrName);
        return row?["teacher"]?.GetValue<string>() ?? "";
    }
}

/// <summary>总档案</summary>
public sealed class ScheduleProfile
{
    public string Name { get; set; } = "总档案-1";
    public string Course { get; set; } = "";
    public string Timetable { get; set; } = "";
    public string Duty { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Roster { get; set; } = "";
    public string WeekStart { get; set; } = "";
    public int PrepareMinutes { get; set; } = 0;
    public List<string> Plans { get; set; } = new();
    // 轮换偏移 索引=周期
    public List<int> WeekOffsets { get; set; } = new();
    public List<JsonObject> Courses { get; set; } = new();
    public List<JsonObject> Overrides { get; set; } = new();
    public List<JsonObject> Patches { get; set; } = new();

    /// <summary>读偏移表</summary>
    private static void ReadWeekOffsets(JsonNode? node, List<int> target)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                if (int.TryParse(key, out var cycle) && cycle > 0 && value is not null)
                {
                    while (target.Count <= cycle)
                    {
                        target.Add(0);
                    }
                    target[cycle] = value.GetValue<int>();
                }
            }
        }
        else if (node is JsonArray arr)
        {
            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is null)
                {
                    continue;
                }
                while (target.Count <= i)
                {
                    target.Add(0);
                }
                target[i] = arr[i]!.GetValue<int>();
            }
        }
    }

    private static JsonArray ToArray(List<JsonObject> list)
    {
        var arr = new JsonArray();
        foreach (var o in list)
        {
            arr.Add(o.DeepClone());
        }
        return arr;
    }

    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            ["name"] = Name,
            ["course"] = Course,
            ["timetable"] = Timetable,
            ["duty"] = Duty,
            ["subject"] = Subject,
            ["roster"] = Roster,
        };
        if (WeekStart.Length > 0)
        {
            obj["weekStart"] = WeekStart;
        }
        if (PrepareMinutes > 0)
        {
            obj["prepareMinutes"] = PrepareMinutes;
        }
        if (Plans.Count > 0)
        {
            var plans = new JsonArray();
            foreach (var plan in Plans)
            {
                plans.Add(plan);
            }
            obj["plans"] = plans;
        }
        if (WeekOffsets.Count > 0)
        {
            var offsets = new JsonObject();
            for (var cycle = 1; cycle < WeekOffsets.Count; cycle++)
            {
                if (WeekOffsets[cycle] != 0)
                {
                    offsets[cycle.ToString()] = WeekOffsets[cycle];
                }
            }
            if (offsets.Count > 0)
            {
                obj["weekOffsets"] = offsets;
            }
        }
        if (Courses.Count > 0)
        {
            obj["courses"] = ToArray(Courses);
        }
        if (Overrides.Count > 0)
        {
            obj["overrides"] = ToArray(Overrides);
        }
        if (Patches.Count > 0)
        {
            obj["patches"] = ToArray(Patches);
        }
        return obj;
    }

    public static ScheduleProfile FromJson(JsonObject obj)
    {
        var profile = new ScheduleProfile
        {
            Name = obj["name"]?.GetValue<string>() ?? "总档案-1",
            Course = obj["course"]?.GetValue<string>() ?? "",
            Timetable = obj["timetable"]?.GetValue<string>() ?? "",
            Duty = obj["duty"]?.GetValue<string>() ?? "",
            Subject = obj["subject"]?.GetValue<string>() ?? "",
            Roster = obj["roster"]?.GetValue<string>() ?? "",
            WeekStart = obj["weekStart"]?.GetValue<string>() ?? "",
            PrepareMinutes = obj["prepareMinutes"]?.GetValue<int>() ?? 0,
        };
        ReadWeekOffsets(obj["weekOffsets"], profile.WeekOffsets);
        return profile;
    }

    /// <summary>补载列表 深拷贝</summary>
    public static ScheduleProfile FromJsonFull(JsonObject obj)
    {
        var profile = FromJson(obj);
        Fill(obj["courses"], profile.Courses);
        Fill(obj["overrides"], profile.Overrides);
        Fill(obj["patches"], profile.Patches);
        if (obj["plans"] is JsonArray plans)
        {
            foreach (var plan in plans)
            {
                var name = plan?.GetValue<string>() ?? "";
                if (name.Length > 0)
                {
                    profile.Plans.Add(name);
                }
            }
        }
        return profile;

        static void Fill(JsonNode? node, List<JsonObject> target)
        {
            if (node is not JsonArray arr)
            {
                return;
            }
            foreach (var o in arr.OfType<JsonObject>())
            {
                target.Add((JsonObject)o.DeepClone());
            }
        }
    }

    public void Save(string? filepath = null)
    {
        filepath ??= ScheduleStore.MasterPath(Name);
        ScheduleStore.WriteJson(filepath, ToJson());
    }

    /// <summary>清7天外过期规则</summary>
    public bool CleanExpiredDateRules(DateTime today)
    {
        var cutoff = DateOnly.FromDateTime(today).AddDays(-7);
        var before = Overrides.Count + Patches.Count;
        Overrides.RemoveAll(o =>
            DateOnly.TryParse(o["end"]?.GetValue<string>(), out var e) && e < cutoff);
        Patches.RemoveAll(p =>
            DateOnly.TryParse(p["date"]?.GetValue<string>(), out var d) && d < cutoff);
        return Overrides.Count + Patches.Count != before;
    }

    /// <summary>计划名全集</summary>
    public List<string> AllPlanNames()
    {
        var names = new List<string>();
        void Add(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name))
            {
                names.Add(name);
            }
        }
        foreach (var plan in Plans)
        {
            Add(plan);
        }
        Add(Course);
        foreach (var entry in Courses)
        {
            Add(entry["course"]?.GetValue<string>() ?? "");
        }
        return names;
    }

    /// <summary>补默认计划</summary>
    public bool EnsurePlans()
    {
        if (Course.Length == 0 || Plans.Contains(Course))
        {
            return false;
        }
        Plans.Add(Course);
        return true;
    }

    public void AddPlan(string name)
    {
        if (name.Length == 0 || Plans.Contains(name))
        {
            return;
        }
        Plans.Add(name);
    }

    /// <summary>删计划</summary>
    public bool RemovePlan(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }
        var changed = Plans.Remove(name);
        if (Courses.RemoveAll(c => (c["course"]?.GetValue<string>() ?? "") == name) > 0)
        {
            changed = true;
        }
        if (Course == name)
        {
            Course = Plans.FirstOrDefault() ?? "";
            changed = true;
        }
        return changed;
    }

    public static ScheduleProfile Load(string filepath) =>
        FromJsonFull(JsonNode.Parse(File.ReadAllText(filepath))!.AsObject());

    /// <summary>导出捆绑分档案</summary>
    public JsonObject ExportBundle()
    {
        var bundle = new JsonObject
        {
            ["kind"] = "glimpseon-schedule-bundle",
            ["master"] = ToJson(),
        };
        var subOf = new Func<string, JsonObject?>(type => type switch
        {
            "course" when Course.Length > 0 && File.Exists(ScheduleStore.SubPath("course", Course)) =>
                CourseDoc.Load(ScheduleStore.SubPath("course", Course)).ToJson(),
            "timetable" when Timetable.Length > 0 && File.Exists(ScheduleStore.SubPath("timetable", Timetable)) =>
                TimetableDoc.Load(ScheduleStore.SubPath("timetable", Timetable)).ToJson(),
            "duty" when Duty.Length > 0 && File.Exists(ScheduleStore.SubPath("duty", Duty)) =>
                DutyDoc.Load(ScheduleStore.SubPath("duty", Duty)).ToJson(),
            "subject" when Subject.Length > 0 && File.Exists(ScheduleStore.SubPath("subject", Subject)) =>
                SubjectDoc.Load(ScheduleStore.SubPath("subject", Subject)).ToJson(),
            "roster" when Roster.Length > 0 && File.Exists(ScheduleStore.SubPath("roster", Roster)) =>
                RosterDoc.Load(ScheduleStore.SubPath("roster", Roster)).ToJson(),
            _ => null,
        });
        var subs = new JsonObject();
        foreach (var type in ScheduleStore.SubTypes)
        {
            var doc = subOf(type);
            if (doc is not null)
            {
                subs[type] = doc;
            }
        }
        bundle["subs"] = subs;
        var plans = new JsonObject();
        foreach (var planName in AllPlanNames())
        {
            var path = ScheduleStore.SubPath("course", planName);
            if (File.Exists(path))
            {
                plans[planName] = CourseDoc.Load(path).ToJson();
            }
        }
        bundle["plans"] = plans;
        return bundle;
    }

    /// <summary>导入解包绑定</summary>
    public static ScheduleProfile ImportBundle(JsonObject bundle, string name)
    {
        var master = new ScheduleProfile { Name = name };
        string? innerCourse = null;
        string? innerTimetable = null;
        if (bundle["master"] is JsonObject mo)
        {
            var inner = FromJsonFull(mo);
            innerCourse = inner.Course;
            innerTimetable = inner.Timetable;
            master.Course = inner.Course;
            master.Timetable = inner.Timetable;
            master.Duty = inner.Duty;
            master.Subject = inner.Subject;
            master.Roster = inner.Roster;
            master.WeekStart = inner.WeekStart;
            master.PrepareMinutes = inner.PrepareMinutes;
            master.WeekOffsets = new List<int>(inner.WeekOffsets);
            master.Courses = inner.Courses;
            master.Overrides = inner.Overrides;
            master.Patches = inner.Patches;
        }
        if (bundle["subs"] is JsonObject subs)
        {
            foreach (var type in ScheduleStore.SubTypes)
            {
                if (subs[type] is JsonObject doc)
                {
                    var subName = ScheduleStore.NextSubName(type);
                    var renamed = (JsonObject)doc.DeepClone();
                    renamed["name"] = subName;
                    ScheduleStore.WriteJson(ScheduleStore.SubPath(type, subName), renamed);
                    switch (type)
                    {
                        case "course": master.Course = subName; break;
                        case "timetable": master.Timetable = subName; break;
                        case "duty": master.Duty = subName; break;
                        case "subject": master.Subject = subName; break;
                        case "roster": master.Roster = subName; break;
                    }
                }
            }
            if (innerCourse is { Length: > 0 })
            {
                ScheduleStore.RemapListCourseRefs(master.Courses, innerCourse, master.Course);
                ScheduleStore.RemapListCourseRefs(master.Overrides, innerCourse, master.Course);
            }
        }
        var planMap = new Dictionary<string, string>();
        if (innerCourse is { Length: > 0 } && master.Course.Length > 0)
        {
            planMap[innerCourse] = master.Course;
        }
        if (bundle["plans"] is JsonObject plans)
        {
            foreach (var (oldName, node) in plans)
            {
                if (node is not JsonObject doc)
                {
                    continue;
                }
                var newName = planMap.TryGetValue(oldName, out var mapped) ? mapped : ScheduleStore.NextSubName("course");
                var renamed = (JsonObject)doc.DeepClone();
                renamed["name"] = newName;
                var planTimetable = renamed["timetable"]?.GetValue<string>() ?? "";
                if (planTimetable == innerTimetable ||
                    !File.Exists(ScheduleStore.SubPath("timetable", planTimetable)))
                {
                    renamed["timetable"] = master.Timetable;
                }
                ScheduleStore.WriteJson(ScheduleStore.SubPath("course", newName), renamed);
                planMap[oldName] = newName;
                master.AddPlan(newName);
            }
        }
        if (planMap.Count > 0)
        {
            foreach (var entry in master.Overrides)
            {
                var course = entry["course"]?.GetValue<string>() ?? "";
                if (course.Length > 0 && planMap.TryGetValue(course, out var mapped))
                {
                    entry["course"] = mapped;
                }
            }
            foreach (var entry in master.Courses)
            {
                var course = entry["course"]?.GetValue<string>() ?? "";
                if (course.Length > 0 && planMap.TryGetValue(course, out var mapped))
                {
                    entry["course"] = mapped;
                }
            }
        }
        master.EnsurePlans();
        master.RepairBindings();
        master.Save();
        return master;
    }

    /// <summary>补齐缺失绑定</summary>
    public bool RepairBindings()
    {
        var changed = false;
        var newCourse = false;
        if (Course.Length == 0 || !File.Exists(ScheduleStore.SubPath("course", Course)))
        {
            Course = ScheduleStore.NextSubName("course");
            new CourseDoc { Name = Course }.Save();
            newCourse = true;
            changed = true;
        }
        if (Timetable.Length == 0 || !File.Exists(ScheduleStore.SubPath("timetable", Timetable)))
        {
            Timetable = ScheduleStore.NextSubName("timetable");
            new TimetableDoc { Name = Timetable }.Save();
            changed = true;
        }
        if (Duty.Length == 0 || !File.Exists(ScheduleStore.SubPath("duty", Duty)))
        {
            Duty = ScheduleStore.NextSubName("duty");
            new DutyDoc { Name = Duty }.Save();
            changed = true;
        }
        if (Subject.Length == 0 || !File.Exists(ScheduleStore.SubPath("subject", Subject)))
        {
            Subject = ScheduleStore.NextSubName("subject");
            new SubjectDoc { Name = Subject, Rows = ScheduleStore.DefaultSubjectRows() }.Save();
            changed = true;
        }
        if (Roster.Length == 0 || !File.Exists(ScheduleStore.SubPath("roster", Roster)))
        {
            Roster = ScheduleStore.NextSubName("roster");
            new RosterDoc { Name = Roster }.Save();
            changed = true;
        }
        if (newCourse && Timetable.Length > 0)
        {
            var course = CourseDoc.LoadOrDefault(Course);
            course.Timetable = Timetable;
            course.Save();
        }
        changed |= EnsurePlans();
        return changed;
    }
}

/// <summary>课表日期规则</summary>
public static class ScheduleRules
{
    /// <summary>Euclid mod 恒非负</summary>
    public static int EuclidMod(int x, int m) => ((x % m) + m) % m;

    /// <summary>默认开学日期</summary>
    public static DateOnly DefaultWeekStart(DateOnly today) =>
        new(today.Month >= 9 ? today.Year : today.Year - 1, 9, 1);

    /// <summary>weekStart 对齐周一</summary>
    public static DateOnly? ParseWeekStart(string weekStart) =>
        DateOnly.TryParse(weekStart, out var d)
            ? d.AddDays(-(((int)d.DayOfWeek + 6) % 7))
            : null;

    /// <summary>经过周数 向-∞取整</summary>
    public static int ElapsedWeeks(DateOnly date, DateOnly weekStart) =>
        (int)Math.Floor((date.DayNumber - weekStart.DayNumber) / 7.0);

    /// <summary>周次 首周=1</summary>
    public static int? GetWeekNumber(DateOnly date, string weekStart) =>
        ParseWeekStart(weekStart) is { } ws ? ElapsedWeeks(date, ws) + 1 : null;

    /// <summary>轮换槽位 1..total, 0=不轮换</summary>
    public static int RotationPosition(DateOnly date, string weekStart, int weekTotal, IReadOnlyList<int>? weekOffsets = null)
    {
        if (weekTotal <= 0 || ParseWeekStart(weekStart) is not { } ws)
        {
            return 0;
        }
        var offset = weekOffsets is not null && weekTotal < weekOffsets.Count ? weekOffsets[weekTotal] : 0;
        return EuclidMod(ElapsedWeeks(date, ws) + offset, weekTotal) + 1;
    }

    /// <summary>整日覆盖条目</summary>
    public sealed record DayOverride(string Kind, string Name, string CourseName, JsonObject Entry);

    /// <summary>整日覆盖 首个有效命中</summary>
    public static DayOverride? ResolveOverride(ScheduleProfile profile, DateOnly date)
    {
        foreach (var o in profile.Overrides)
        {
            var kind = o["kind"]?.GetValue<string>() ?? "";
            if (kind is not ("plan" or "exam" or "holiday"))
            {
                continue;
            }
            if (!DateOnly.TryParse(o["start"]?.GetValue<string>(), out var start) ||
                !DateOnly.TryParse(o["end"]?.GetValue<string>(), out var end) ||
                date < start || date > end)
            {
                continue;
            }
            var name = o["name"]?.GetValue<string>() ?? "";
            var course = o["course"]?.GetValue<string>() ?? "";
            var hit = kind switch
            {
                "plan" when course.Length > 0 => new DayOverride(kind, name, course, o),
                "exam" when name.Length > 0 => new DayOverride(kind, name, "", o),
                "holiday" => new DayOverride(kind, name.Length > 0 ? name : AppUtils.Tr("schedule.src_holiday"), "", o),
                _ => null,
            };
            // 残缺条目跳过 续扫后续
            if (hit is not null)
            {
                return hit;
            }
        }
        return null;
    }

    /// <summary>单节覆盖 漂移→NeedsCheck</summary>
    public sealed record PeriodPatch(
        string PeriodId,
        int Index,
        string SubjectId,
        string SubjectName,
        string Room,
        string Note,
        bool NeedsCheck);

    /// <summary>period索引 兼容num/str</summary>
    public static int ReadPeriod(JsonObject p)
    {
        if (p["period"] is not JsonValue jv)
        {
            return -1;
        }
        return jv.TryGetValue<int>(out var n)
            ? n
            : jv.TryGetValue<string>(out var s) && int.TryParse(s, out var n2) ? n2 : -1;
    }

    /// <summary>补丁时段ID</summary>
    public static string ReadPeriodId(JsonObject p, TimetableDoc timetable)
    {
        var id = p["periodId"]?.GetValue<string>() ?? "";
        if (id.Length > 0 && timetable.IndexOfId(id) >= 0)
        {
            return id;
        }
        var index = ReadPeriod(p);
        return index >= 0 && index < timetable.Periods.Count ? timetable.IdAt(index) : "";
    }

    /// <summary>补丁科目ID</summary>
    public static string ReadSubjectId(JsonObject p, SubjectDoc subject)
    {
        var id = p["subjectId"]?.GetValue<string>() ?? "";
        if (id.Length > 0)
        {
            return subject.ResolveId(id);
        }
        return subject.ResolveId(p["subject"]?.GetValue<string>() ?? "");
    }

    /// <summary>当日 patch 列表</summary>
    public static List<PeriodPatch> ResolvePatches(
        ScheduleProfile profile,
        DateOnly date,
        TimetableDoc timetable,
        SubjectDoc subject)
    {
        var list = new List<PeriodPatch>();
        foreach (var p in profile.Patches)
        {
            if (!DateOnly.TryParse(p["date"]?.GetValue<string>(), out var d) || d != date)
            {
                continue;
            }
            var periodId = ReadPeriodId(p, timetable);
            if (periodId.Length == 0)
            {
                continue;
            }
            var index = timetable.IndexOfId(periodId);
            if (index < 0)
            {
                continue;
            }
            var subjectId = ReadSubjectId(p, subject);
            if (subjectId.Length == 0)
            {
                continue;
            }
            var expect = p["expectStart"]?.GetValue<string>() ?? "";
            var actual = timetable.Periods[index]["start"]?.GetValue<string>() ?? "";
            list.Add(new PeriodPatch(
                periodId,
                index,
                subjectId,
                subject.NameOf(subjectId),
                p["room"]?.GetValue<string>() ?? "",
                p["note"]?.GetValue<string>() ?? "",
                expect.Length > 0 && actual != expect));
        }
        return list;
    }

    /// <summary>单双周标识 odd/even</summary>
    public static string? WeekParity(ScheduleProfile profile, DateOnly date)
    {
        if (ParseWeekStart(profile.WeekStart) is null || !HasTwoWeekRotation(profile))
        {
            return null;
        }
        return RotationPosition(date, profile.WeekStart, 2, profile.WeekOffsets) == 1 ? "odd" : "even";
    }

    /// <summary>两周轮换检测</summary>
    public static bool HasTwoWeekRotation(ScheduleProfile profile)
    {
        foreach (var c in profile.Courses)
        {
            if ((c["weekTotal"]?.GetValue<int>() ?? 0) == 2 &&
                (c["weekDiv"]?.GetValue<int>() ?? 0) is 1 or 2)
            {
                return true;
            }
        }
        foreach (var name in profile.AllPlanNames())
        {
            var doc = CourseDoc.LoadOrDefault(name);
            if (doc.WeekTotal == 2 && doc.WeekDiv is 1 or 2)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>轮换命中</summary>
    private static string? ResolveCoursesEntry(ScheduleProfile profile, DateOnly date)
    {
        string? best = null;
        var bestScore = -1;
        foreach (var c in profile.Courses)
        {
            var course = c["course"]?.GetValue<string>() ?? "";
            if (course.Length == 0 || !MatchesEntry(profile, c, date))
            {
                continue;
            }
            var specific = c["weeks"] is JsonArray { Count: > 0 } ||
                           ((c["weekDiv"]?.GetValue<int>() ?? 0) > 0 &&
                            (c["weekTotal"]?.GetValue<int>() ?? 0) > 0);
            var score = specific ? 1 : 0;
            if (score > bestScore)
            {
                bestScore = score;
                best = course;
            }
        }
        return best;
    }

    /// <summary>条目周次命中 缺省每周</summary>
    private static bool MatchesEntry(ScheduleProfile profile, JsonObject entry, DateOnly date)
    {
        if (entry["weeks"] is JsonArray weeks && weeks.Count > 0)
        {
            if (ParseWeekStart(profile.WeekStart) is null)
            {
                return false;
            }
            var weekNum = GetWeekNumber(date, profile.WeekStart) ?? 0;
            foreach (var w in weeks)
            {
                if (w?.GetValue<int>() == weekNum)
                {
                    return true;
                }
            }
            return false;
        }
        var div = entry["weekDiv"]?.GetValue<int>() ?? 0;
        var total = entry["weekTotal"]?.GetValue<int>() ?? 0;
        if (div <= 0 || total <= 0)
        {
            return true;
        }
        if (ParseWeekStart(profile.WeekStart) is null)
        {
            return false;
        }
        return RotationPosition(date, profile.WeekStart, total, profile.WeekOffsets) == div;
    }

    /// <summary>计划解析</summary>
    public static string? ResolvePlanName(
        ScheduleProfile profile,
        DateOnly date,
        Func<string, CourseDoc?> loader)
    {
        var dayKey = TimetableResolver.DayKey(date);
        var weekday = (int)date.DayOfWeek;
        var plans = new List<(string Name, CourseDoc Doc)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in profile.AllPlanNames())
        {
            if (name.Length == 0 || !seen.Add(name))
            {
                continue;
            }
            var doc = loader(name);
            if (doc is null)
            {
                continue;
            }
            plans.Add((name, doc));
        }

        var hasOwnCycleRules = plans.Any(p => p.Doc.WeekTotal >= 2 && p.Doc.WeekDiv >= 1);

        // 旧轮换兜底
        string? legacyHit = null;
        if (!hasOwnCycleRules)
        {
            legacyHit = ResolveCoursesEntry(profile, date);
            if (legacyHit is not null)
            {
                var target = plans.FirstOrDefault(p => p.Name == legacyHit);
                if (target.Name is null)
                {
                    return legacyHit;
                }
                // 周期/星期不符
                if (target.Doc.WeekTotal >= 2 ||
                    (target.Doc.Weekday >= 0 && target.Doc.Weekday != weekday))
                {
                    legacyHit = null;
                }
            }
        }

        // 周期未命中
        var cycleMiss = false;
        foreach (var (_, doc) in plans)
        {
            if (doc.WeekTotal < 2 || doc.WeekDiv < 1)
            {
                continue;
            }
            if (doc.Weekday >= 0 && doc.Weekday != weekday)
            {
                continue;
            }
            if (!doc.MatchesDate(profile, date))
            {
                cycleMiss = true;
            }
        }

        string? best = null;
        var bestScore = -1;
        foreach (var (name, doc) in plans)
        {
            var isLegacyHit = legacyHit is not null && name == legacyHit;
            if (!doc.MatchesDate(profile, date) && !isLegacyHit)
            {
                continue;
            }
            var weekdaySpecific = doc.Weekday >= 0;
            var cycleSpecific = doc.WeekTotal >= 2 && doc.WeekDiv >= 1;
            var isDefault = name == profile.Course;
            // 仅星期专属补位
            if (cycleMiss && !weekdaySpecific && !cycleSpecific)
            {
                continue;
            }
            // 空表不占位
            if (!weekdaySpecific && !cycleSpecific && !isLegacyHit && !isDefault && !HasContentForDay(doc, dayKey))
            {
                continue;
            }
            var score = 0;
            if (weekdaySpecific)
            {
                score += 4;
            }
            if (cycleSpecific)
            {
                score += 2;
            }
            if (isLegacyHit)
            {
                score += 2;
            }
            if (isDefault)
            {
                score += 1;
            }
            if (score > bestScore)
            {
                bestScore = score;
                best = name;
            }
        }
        if (best is not null)
        {
            return best;
        }
        if (legacyHit is not null)
        {
            return legacyHit;
        }
        if (cycleMiss)
        {
            return null;
        }
        // 回落默认
        return profile.Course.Length > 0 ? profile.Course : null;
    }

    /// <summary>迁移旧轮换</summary>
    public static int MigrateLegacyPlanRules(ScheduleProfile profile)
    {
        var changed = 0;
        foreach (var entry in profile.Courses)
        {
            var name = entry["course"]?.GetValue<string>() ?? "";
            var div = entry["weekDiv"]?.GetValue<int>() ?? 0;
            var total = entry["weekTotal"]?.GetValue<int>() ?? 0;
            if (name.Length == 0 || total < 2 || div < 1 || div > total)
            {
                continue;
            }
            var path = ScheduleStore.SubPath("course", name);
            if (!File.Exists(path))
            {
                continue;
            }
            var doc = CourseDoc.Load(path);
            if (doc.WeekTotal >= 2 && doc.WeekDiv >= 1)
            {
                continue;
            }
            doc.Rule["weekTotal"] = total;
            doc.Rule["weekDiv"] = div;
            doc.Save(path);
            changed++;
        }
        return changed;
    }

    /// <summary>星期有课</summary>
    private static bool HasContentForDay(CourseDoc doc, string dayKey)
    {
        foreach (var (_, row) in doc.Courses)
        {
            if ((row[dayKey]?.GetValue<string>() ?? "").Length > 0)
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>档案目录管理与迁移</summary>
public static class ScheduleStore
{
    public const string DefaultMasterName = "总档案-1";
    public static readonly string[] SubTypes = ["course", "timetable", "duty", "subject", "roster"];

    public static string MasterDir => Path.Combine(Paths.DataProfile, "schedule");

    public static string SubDir(string type) => Path.Combine(Paths.DataProfile, type);

    public static string MasterPath(string name) => Path.Combine(MasterDir, $"{name}.json");

    public static string SubPath(string type, string name) => Path.Combine(SubDir(type), $"{name}.json");

    private static readonly Regex InvalidChars = new(@"[\\/:*?""<>|]", RegexOptions.Compiled);

    // 档案落盘通知
    public static event Action<string>? Written;

    public static string SanitizeName(string name) => InvalidChars.Replace(name.Trim(), "").Trim();

    private static List<string> ListJson(string dir)
    {
        Directory.CreateDirectory(dir);
        return Directory.EnumerateFiles(dir, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<string> ListMasters() => ListJson(MasterDir);

    public static List<string> ListSubs(string type) => ListJson(SubDir(type));

    public static void WriteJson(string filepath, JsonObject obj)
    {
        var dir = Path.GetDirectoryName(filepath);
        if (string.IsNullOrEmpty(dir))
        {
            dir = ".";
        }
        Directory.CreateDirectory(dir);
        var fileName = Path.GetFileName(filepath);
        try
        {
            foreach (var stale in Directory.EnumerateFiles(dir, fileName + ".tmp-*"))
            {
                File.Delete(stale);
            }
        }
        catch (Exception cleanup)
        {
            Log.Debug($"[档案] 旧临时文件清理失败: {cleanup.Message}");
        }
        var text = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var temp = $"{filepath}.tmp-{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(true);
            }
            File.Move(temp, filepath, true);
        }
        catch
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception cleanup)
            {
                Log.Debug($"[档案] 临时文件清理失败: {cleanup.Message}");
            }
            throw;
        }
        if (Written is { } handler)
        {
            try
            {
                handler(filepath);
            }
            catch (Exception e)
            {
                Log.Debug($"[档案] 写入通知失败: {e.Message}");
            }
        }
    }

    private static bool _tempCleaned;

    /// <summary>清理临时文件</summary>
    public static void CleanTempFiles()
    {
        if (_tempCleaned)
        {
            return;
        }
        _tempCleaned = true;
        foreach (var dir in new[] { MasterDir }.Concat(SubTypes.Select(SubDir)))
        {
            try
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }
                foreach (var file in Directory.EnumerateFiles(dir, "*.tmp-*"))
                {
                    File.Delete(file);
                    Log.Info($"[档案] 已清理遗留临时文件: {file}");
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[档案] 清理临时文件失败: {e.Message}");
            }
        }
    }

    public static string NextMasterName()
    {
        var names = ListMasters();
        for (var i = 1; i < 10000; i++)
        {
            if (!names.Contains($"总档案-{i}"))
            {
                return $"总档案-{i}";
            }
        }
        return $"总档案-{DateTime.Now:HHmmss}";
    }

    public static string NextSubName(string type)
    {
        var prefix = type switch
        {
            "course" => "课表",
            "timetable" => "时间表",
            "duty" => "值周表",
            "roster" => "花名册",
            _ => "学科",
        };
        var names = ListSubs(type);
        for (var i = 1; i < 10000; i++)
        {
            if (!names.Contains($"{prefix}-{i}"))
            {
                return $"{prefix}-{i}";
            }
        }
        return $"{prefix}-{DateTime.Now:HHmmss}";
    }

    public static ScheduleProfile LoadMaster(string name)
    {
        var profile = ScheduleProfile.Load(MasterPath(name));
        var changed = false;
        if (profile.Name != name)
        {
            profile.Name = name;
            changed = true;
        }
        if (!DateOnly.TryParse(profile.WeekStart, out _))
        {
            profile.WeekStart = ScheduleRules.DefaultWeekStart(
                DateOnly.FromDateTime(AppUtils.PreciseNow())).ToString("yyyy-MM-dd");
            changed = true;
        }
        if (changed)
        {
            profile.Save();
        }
        return profile;
    }

    public static void RenameMaster(string oldName, string newName)
    {
        newName = SanitizeName(newName);
        if (newName.Length == 0 || File.Exists(MasterPath(newName)))
        {
            Log.Warning($"[档案] 总档案重命名放弃: {oldName} -> {newName}");
            return;
        }
        File.Move(MasterPath(oldName), MasterPath(newName));
        try
        {
            var doc = JsonNode.Parse(File.ReadAllText(MasterPath(newName)))!.AsObject();
            doc["name"] = newName;
            WriteJson(MasterPath(newName), doc);
        }
        catch (Exception e)
        {
            Log.Warning($"[档案] 总档案改名写回失败: {e.Message}");
        }
        Log.Info($"[档案] 总档案重命名: {oldName} -> {newName}");
    }

    public static void DeleteMaster(string name)
    {
        if (File.Exists(MasterPath(name)))
        {
            File.Delete(MasterPath(name));
            Log.Info($"[档案] 总档案已删除: {name}");
        }
    }

    public static void CopyMaster(string name)
    {
        var target = NextMasterName();
        var profile = LoadMaster(name);
        profile.Name = target;
        profile.Save();
        Log.Info($"[档案] 总档案已复制: {name} -> {target}");
    }

    /// <summary>分档案重命名 同步引用</summary>
    public static void RenameSub(string type, string oldName, string newName)
    {
        newName = SanitizeName(newName);
        if (newName.Length == 0 || File.Exists(SubPath(type, newName)))
        {
            Log.Warning($"[档案] {type} 分档案重命名放弃: {oldName} -> {newName}");
            return;
        }
        File.Move(SubPath(type, oldName), SubPath(type, newName));
        try
        {
            var doc = JsonNode.Parse(File.ReadAllText(SubPath(type, newName)))!.AsObject();
            doc["name"] = newName;
            WriteJson(SubPath(type, newName), doc);
        }
        catch (Exception e)
        {
            Log.Warning($"[档案] 分档案改名写回失败: {e.Message}");
        }
        foreach (var masterName in ListMasters())
        {
            var master = LoadMaster(masterName);
            var changed = false;
            if (type == "course" && master.Course == oldName) { master.Course = newName; changed = true; }
            if (type == "timetable" && master.Timetable == oldName) { master.Timetable = newName; changed = true; }
            if (type == "duty" && master.Duty == oldName) { master.Duty = newName; changed = true; }
            if (type == "subject" && master.Subject == oldName) { master.Subject = newName; changed = true; }
            if (type == "roster" && master.Roster == oldName) { master.Roster = newName; changed = true; }
            if (type == "course")
            {
                var planIndex = master.Plans.IndexOf(oldName);
                if (planIndex >= 0)
                {
                    master.Plans[planIndex] = newName;
                    changed = true;
                }
                changed |= RemapListCourseRefs(master.Courses, oldName, newName);
                changed |= RemapListCourseRefs(master.Overrides, oldName, newName);
            }
            if (changed)
            {
                master.Save();
            }
        }
        Log.Info($"[档案] {type} 分档案重命名: {oldName} -> {newName}");
    }

    /// <summary>分档案删除 同步清引用</summary>
    public static void DeleteSub(string type, string name)
    {
        if (File.Exists(SubPath(type, name)))
        {
            File.Delete(SubPath(type, name));
        }
        foreach (var masterName in ListMasters())
        {
            var master = LoadMaster(masterName);
            var changed = false;
            if (type == "course")
            {
                changed |= master.RemovePlan(name);
                changed |= RemapListCourseRefs(master.Overrides, name, "");
            }
            else if (type == "timetable" && master.Timetable == name) { master.Timetable = ""; changed = true; }
            else if (type == "duty" && master.Duty == name) { master.Duty = ""; changed = true; }
            else if (type == "subject" && master.Subject == name) { master.Subject = ""; changed = true; }
            else if (type == "roster" && master.Roster == name) { master.Roster = ""; changed = true; }
            if (changed)
            {
                master.Save();
            }
        }
        Log.Info($"[档案] {type} 分档案已删除: {name}");
    }

    /// <summary>course引用重映射</summary>
    internal static bool RemapListCourseRefs(List<JsonObject> list, string oldName, string newName)
    {
        var changed = false;
        foreach (var entry in list)
        {
            if (entry["course"]?.GetValue<string>() == oldName)
            {
                entry["course"] = newName;
                changed = true;
            }
        }
        return changed;
    }

    public static string CopySub(string type, string name)
    {
        var target = NextSubName(type);
        var src = SubPath(type, name);
        if (!File.Exists(src))
        {
            return "";
        }
        var doc = JsonNode.Parse(File.ReadAllText(src))!.AsObject();
        doc["name"] = target;
        if (type == "timetable")
        {
            ReassignPeriodIds(doc);
        }
        WriteJson(SubPath(type, target), doc);
        Log.Info($"[档案] {type} 分档案已复制: {name} -> {target}");
        return target;
    }

    /// <summary>分档案导入 返新名</summary>
    public static string ImportSub(string type, string filePath)
    {
        var target = NextSubName(type);
        var doc = JsonNode.Parse(File.ReadAllText(filePath))!.AsObject();
        doc["name"] = target;
        if (type == "timetable" && PeriodIdConflicts(doc))
        {
            ReassignPeriodIds(doc);
        }
        WriteJson(SubPath(type, target), doc);
        Log.Info($"[档案] {type} 分档案已导入: {filePath} -> {target}");
        return target;
    }

    /// <summary>时段ID冲突检测</summary>
    private static bool PeriodIdConflicts(JsonObject doc)
    {
        if (doc["periods"] is not JsonArray periods)
        {
            return false;
        }
        var ids = periods.OfType<JsonObject>()
            .Select(p => p["id"]?.GetValue<string>() ?? "")
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0)
        {
            return false;
        }
        foreach (var name in ListSubs("timetable"))
        {
            try
            {
                var other = JsonNode.Parse(File.ReadAllText(SubPath("timetable", name)))!.AsObject();
                if (other["periods"] is JsonArray otherPeriods &&
                    otherPeriods.OfType<JsonObject>()
                        .Any(p => ids.Contains(p["id"]?.GetValue<string>() ?? "")))
                {
                    return true;
                }
            }
            catch (Exception e)
            {
                Log.Debug($"[档案] 时段ID检测跳过 {name}: {e.Message}");
            }
        }
        return false;
    }

    /// <summary>重排时段ID</summary>
    private static void ReassignPeriodIds(JsonObject doc)
    {
        if (doc["periods"] is not JsonArray periods)
        {
            return;
        }
        foreach (var period in periods.OfType<JsonObject>())
        {
            period["id"] = TimetableDoc.NewId();
        }
    }

    private static readonly HashSet<string> MigratedMasters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>档案迁移</summary>
    public static bool EnsureMigrated(ScheduleProfile master)
    {
        var key = MasterPath(master.Name);
        if (!MigratedMasters.Add(key))
        {
            return false;
        }
        MigrateMaster(master);
        return true;
    }

    private static void MigrateMaster(ScheduleProfile master)
    {
        var timetables = new Dictionary<string, TimetableDoc>();
        TimetableDoc LoadTimetable(string name)
        {
            if (name.Length == 0)
            {
                return new TimetableDoc();
            }
            if (!timetables.TryGetValue(name, out var doc))
            {
                doc = TimetableDoc.LoadOrDefault(name);
                timetables[name] = doc;
            }
            return doc;
        }

        var subject = SubjectDoc.LoadOrDefault(master.Subject);
        var subjectChanged = subject.EnsureIds();
        var subjectRows = subject.Rows.Count;
        LoadTimetable(master.Timetable);
        var plansBefore = master.Plans.Count;
        master.EnsurePlans();
        var planChanged = false;
        foreach (var planName in master.AllPlanNames())
        {
            var path = SubPath("course", planName);
            if (!File.Exists(path))
            {
                continue;
            }
            var plan = CourseDoc.Load(path);
            var planDirty = false;
            if (plan.Timetable.Length == 0)
            {
                plan.Timetable = master.Timetable;
                planDirty = true;
            }
            var planTimetable = LoadTimetable(plan.Timetable);
            if (plan.MigrateCells(planTimetable, subject))
            {
                planDirty = true;
            }
            if (planDirty)
            {
                plan.Save();
                planChanged = true;
            }
            master.AddPlan(planName);
        }
        var patchChanged = false;
        var masterTimetable = LoadTimetable(master.Timetable);
        foreach (var patch in master.Patches)
        {
            if ((patch["periodId"]?.GetValue<string>() ?? "").Length == 0)
            {
                var id = ScheduleRules.ReadPeriodId(patch, masterTimetable);
                if (id.Length > 0)
                {
                    patch["periodId"] = id;
                    patchChanged = true;
                }
            }
            if ((patch["subjectId"]?.GetValue<string>() ?? "").Length == 0)
            {
                var id = ScheduleRules.ReadSubjectId(patch, subject);
                if (id.Length > 0)
                {
                    patch["subjectId"] = id;
                    patchChanged = true;
                }
            }
        }
        if (subjectChanged || subject.Rows.Count != subjectRows)
        {
            subject.Save();
        }
        if (planChanged || patchChanged || master.Plans.Count != plansBefore)
        {
            master.Save();
        }
    }

    /// <summary>初始化档案库 来源保底</summary>
    public static void EnsureDefaults()
    {
        CleanTempFiles();
        Directory.CreateDirectory(MasterDir);
        foreach (var type in SubTypes)
        {
            Directory.CreateDirectory(SubDir(type));
        }
        if (ListMasters().Count == 0)
        {
            CreateDefault();
        }
        EnsureActiveMaster(Config.ScheduleProfile);
        EnsureActiveMaster(Config.ScheduleProfileCi, "总档案-CI");
        EnsureActiveMaster(Config.ScheduleProfileCw, "总档案-CW");
        var profile = LoadMaster(Config.ScheduleProfile.Value);
        if (profile.RepairBindings())
        {
            profile.Save();
        }
        EnsureMigrated(profile);
    }

    /// <summary>活动总档案校正</summary>
    private static void EnsureActiveMaster(ConfigItem<string> item, string? preferredName = null)
    {
        var masters = ListMasters();
        if (masters.Contains(item.Value))
        {
            return;
        }
        if (preferredName is not null && !masters.Contains(preferredName))
        {
            var master = new ScheduleProfile { Name = preferredName };
            master.RepairBindings();
            master.Save();
            masters = ListMasters();
        }
        if (preferredName is not null && masters.Contains(preferredName))
        {
            item.Value = preferredName;
        }
        else
        {
            item.Value = masters[0];
        }
        Log.Info($"[档案] 活动总档案校正: {item.Group}/{item.Name} = {item.Value}");
    }

    /// <summary>空库默认档案种子</summary>
    private static void CreateDefault()
    {
        var timetable = new TimetableDoc { Name = "时间表-1" };
        timetable.Save();
        var course = new CourseDoc { Name = "课表-1", Timetable = timetable.Name };
        course.Save();
        new DutyDoc { Name = "值周表-1" }.Save();
        new SubjectDoc { Name = "学科-1", Rows = DefaultSubjectRows() }.Save();
        new RosterDoc { Name = "花名册-1" }.Save();
        var master = new ScheduleProfile
        {
            Name = "总档案-1",
            Course = course.Name,
            Timetable = timetable.Name,
            Duty = "值周表-1",
            Subject = "学科-1",
            Roster = "花名册-1",
        };
        master.Plans.Add(course.Name);
        master.Save();
        Log.Info("[档案] 已创建默认总档案: 总档案-1");
    }

    internal static List<JsonObject> DefaultSubjectRows()
    {
        (string Name, string Short)[] seeds =
        [
            ("语文", "语"), ("数学", "数"), ("英语", "英"), ("政治", "政"), ("历史", "史"),
            ("地理", "地"), ("生物", "生"), ("物理", "物"), ("化学", "化"), ("音乐", "音"),
            ("体育", "体"), ("美术", "美"), ("信息技术", "信"), ("心理", "心"), ("劳动", "劳"),
            ("科学", "科"), ("自习", "自"), ("考试", "考"), ("早读", "早"), ("班会", "班"),
            ("社团", "社"), ("选修", "选"),
        ];
        var rows = new List<JsonObject>();
        foreach (var (name, shortName) in seeds)
        {
            var outdoor = name is "音乐" or "信息技术" or "体育" or "社团";
            rows.Add(new JsonObject
            {
                ["id"] = TimetableDoc.NewId(),
                ["name"] = name,
                ["short"] = shortName,
                ["teacher"] = "",
                ["outdoor"] = outdoor,
            });
        }
        return rows;
    }
}

// 花名册导入导出
/// <summary>花名册导入结果</summary>
public sealed class RosterImportResult
{
    public List<JsonObject> Rows { get; } = new();
    public int Skipped { get; set; }
}

public static class RosterExcel
{
    private static readonly string[] NoKeys =
        ["学号", "编号", "序号", "号码", "考号", "座号", "座位号", "no.", "no", "id", "number"];

    private static readonly string[] NameKeys = ["姓名", "名字", "学生", "学员", "name", "student"];

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>按扩展名分派导入</summary>
    public static RosterImportResult Import(string path)
    {
        var table = path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? ReadXlsx(path) : ReadCsv(path);
        var (noCol, nameCol, skip) = MapColumns(table);
        var result = new RosterImportResult();
        for (var i = skip; i < table.Length; i++)
        {
            var row = table[i];
            var name = CellAt(row, nameCol);
            var no = noCol >= 0 ? CellAt(row, noCol) : "";
            if (name.Length == 0 && no.Length == 0)
            {
                continue;
            }
            if (name.Length == 0)
            {
                result.Skipped++;
                continue;
            }
            result.Rows.Add(new JsonObject { ["no"] = no, ["name"] = name });
        }
        return result;
    }

    /// <summary>表头定位 前8行</summary>
    private static (int NoCol, int NameCol, int Skip) MapColumns(string[][] table)
    {
        for (var r = 0; r < Math.Min(8, table.Length); r++)
        {
            var row = table[r];
            int? noCol = null, nameCol = null;
            for (var c = 0; c < row.Length; c++)
            {
                var text = Normalize(row[c]).ToLowerInvariant();
                if (text.Length == 0)
                {
                    continue;
                }
                if (nameCol is null && NameKeys.Any(k => text.Contains(k)))
                {
                    nameCol = c;
                    continue;
                }
                if (noCol is null && NoKeys.Any(k => MatchKey(text, k)))
                {
                    noCol = c;
                }
            }
            if (nameCol is not null)
            {
                return (noCol ?? -1, nameCol.Value, r + 1);
            }
        }
        // 无表头启发 数值列=编号
        if (table.Length > 0)
        {
            var width = table.Max(r => r.Length);
            if (width >= 2)
            {
                var leftNumeric = ColumnNumericish(table, 0);
                var rightNumeric = ColumnNumericish(table, 1);
                if (leftNumeric && !rightNumeric)
                {
                    return (0, 1, 0);
                }
                if (rightNumeric && !leftNumeric)
                {
                    return (1, 0, 0);
                }
            }
        }
        return (-1, 0, 0);
    }

    /// <summary>数值主导列=编号</summary>
    private static bool ColumnNumericish(string[][] table, int col)
    {
        var hits = 0;
        var total = 0;
        for (var r = 0; r < Math.Min(20, table.Length); r++)
        {
            var text = CellAt(table[r], col);
            if (text.Length == 0)
            {
                continue;
            }
            total++;
            if (char.IsDigit(text[0]) && text.All(c => char.IsDigit(c) || c == '.'))
            {
                hits++;
            }
        }
        return total > 0 && hits * 2 >= total;
    }

    /// <summary>短键全等 长键子串</summary>
    private static bool MatchKey(string text, string key) =>
        key is "no" or "id" ? text == key : text.Contains(key);

    private static string CellAt(string[] row, int col) =>
        col >= 0 && col < row.Length ? Normalize(row[col]) : "";

    /// <summary>Trim 全角 折叠空白</summary>
    private static string Normalize(string text)
    {
        var trimmed = text.Trim().Trim('\u3000', '\u00A0').Trim();
        return trimmed.Length == 0 ? "" : string.Join(' ', trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>xlsx sheet 解析为文本矩阵</summary>
    private static string[][] ReadXlsx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        string[]? shared = null;
        var sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (sharedEntry is not null)
        {
            using var s = sharedEntry.Open();
            var doc = XDocument.Load(s);
            shared = doc.Root!.Elements(Main + "si")
                .Select(si => string.Concat(si.Descendants(Main + "t").Select(t => t.Value)))
                .ToArray();
        }

        // 首个 sheet rid->target
        XElement wb;
        using (var s = EntryStream(zip, "xl/workbook.xml"))
        {
            wb = XDocument.Load(s).Root!;
        }
        var firstSheet = wb.Element(Main + "sheets")?.Elements(Main + "sheet").FirstOrDefault()
            ?? throw new InvalidDataException("xlsx 无工作表");
        var rid = firstSheet.Attribute(Rel + "id")?.Value ?? "rId1";
        string target;
        using (var s = EntryStream(zip, "xl/_rels/workbook.xml.rels"))
        {
            var rels = XDocument.Load(s).Root!.Elements(PkgRel + "Relationship");
            target = rels.First(r => r.Attribute("Id")?.Value == rid).Attribute("Target")!.Value;
        }
        if (target.StartsWith('/'))
        {
            target = target[1..];
        }
        else if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
        {
            target = "xl/" + target;
        }

        XElement sheet;
        using (var s = EntryStream(zip, target))
        {
            sheet = XDocument.Load(s).Root!;
        }
        var rows = new List<string[]>();
        foreach (var row in sheet.Descendants(Main + "row"))
        {
            var cells = new SortedDictionary<int, string>();
            foreach (var c in row.Elements(Main + "c"))
            {
                var col = ColumnIndex(c.Attribute("r")?.Value ?? "");
                var type = c.Attribute("t")?.Value ?? "n";
                string text = type switch
                {
                    "s" when shared is not null => c.Element(Main + "v") is { } v
                        && int.TryParse(v.Value, out var si) && si >= 0 && si < shared.Length ? shared[si] : "",
                    "inlineStr" => string.Concat(c.Element(Main + "is")?.Descendants(Main + "t").Select(t => t.Value) ?? []),
                    "b" => c.Element(Main + "v")?.Value == "1" ? "TRUE" : "FALSE",
                    _ => c.Element(Main + "v")?.Value ?? "",
                };
                if (text.Length > 0)
                {
                    cells[col] = text;
                }
            }
            rows.Add(cells.Count == 0 ? [] : cells.Keys.Max() + 1 <= cells.Count
                ? [.. cells.Values]
                : Expand(cells));
        }
        return [.. rows];
    }

    private static string[] Expand(SortedDictionary<int, string> cells)
    {
        var arr = new string[cells.Keys.Max() + 1];
        for (var i = 0; i < arr.Length; i++)
        {
            arr[i] = "";
        }
        foreach (var (k, v) in cells)
        {
            arr[k] = v;
        }
        return arr;
    }

    private static Stream EntryStream(ZipArchive zip, string name)
    {
        var e = zip.GetEntry(name) ?? zip.GetEntry(name.Replace('/', '\\'))
            ?? throw new InvalidDataException($"xlsx 缺少 {name}");
        return e.Open();
    }

    /// <summary>A1 引用转列下标</summary>
    private static int ColumnIndex(string reference)
    {
        var col = 0;
        foreach (var ch in reference)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                col = col * 26 + (ch - 'A' + 1);
            }
            else if (ch is >= 'a' and <= 'z')
            {
                col = col * 26 + (ch - 'a' + 1);
            }
            else
            {
                break;
            }
        }
        return Math.Max(0, col - 1);
    }

    /// <summary>csv 解析 引号转义</summary>
    private static string[][] ReadCsv(string path)
    {
        var text = File.ReadAllText(path);
        var table = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuote = false;
        void EndField()
        {
            fields.Add(field.ToString());
            field.Clear();
        }
        void EndRow()
        {
            EndField();
            table.Add([.. fields]);
            fields.Clear();
        }
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuote)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuote = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuote = true;
            }
            else if (ch == ',')
            {
                EndField();
            }
            else if (ch == '\n')
            {
                EndRow();
            }
            else if (ch == '\r')
            {
                // 兼容裸\r
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
                EndRow();
            }
            else
            {
                field.Append(ch);
            }
        }
        if (field.Length > 0 || fields.Count > 0)
        {
            EndRow();
        }
        return [.. table.Where(r => r.Any(f => f.Trim().Length > 0))];
    }

    /// <summary>导出 csv UTF-8 BOM</summary>
    public static void ExportCsv(string path, IReadOnlyList<JsonObject> rows)
    {
        var sb = new StringBuilder();
        sb.Append("编号,姓名\r\n");
        foreach (var r in rows)
        {
            sb.Append(CsvField(r["no"]?.GetValue<string>() ?? ""));
            sb.Append(',');
            sb.Append(CsvField(r["name"]?.GetValue<string>() ?? ""));
            sb.Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static string CsvField(string text) =>
        text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r')
            ? $"\"{text.Replace("\"", "\"\"")}\""
            : text;

    /// <summary>导出 xlsx inlineStr</summary>
    public static void ExportXlsx(string path, IReadOnlyList<JsonObject> rows)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        WriteEntry(zip, "_rels/.rels",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        WriteEntry(zip, "xl/workbook.xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="花名册" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        WriteEntry(zip, "xl/_rels/workbook.xml.rels",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);

        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append($"""<worksheet xmlns="{Main}"><sheetData>""");
        sb.Append(RowXml(1, "编号", "姓名"));
        for (var i = 0; i < rows.Count; i++)
        {
            var no = rows[i]["no"]?.GetValue<string>() ?? "";
            var name = rows[i]["name"]?.GetValue<string>() ?? "";
            sb.Append(RowXml(i + 2, no, name));
        }
        sb.Append("</sheetData></worksheet>");
        WriteEntry(zip, "xl/worksheets/sheet1.xml", sb.ToString());
    }

    private static string RowXml(int idx, string no, string name) =>
        $"<row r=\"{idx}\">" +
        $"<c r=\"A{idx}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(no)}</t></is></c>" +
        $"<c r=\"B{idx}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(name)}</t></is></c>" +
        "</row>";

    private static string Esc(string text) => text
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        s.Write(Encoding.UTF8.GetBytes(content));
    }
}
