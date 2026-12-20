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
using Xunit;

namespace Glimpseon.Tests;

[Collection("ScheduleProfile")]
public class ScheduleTests
{
    private static ScheduleSnapshot Snap(params (string Key, string Value)[] files)
        => new(files.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

    private static string SeedPeriod(ScheduleProfile master)
    {
        var timetable = TimetableDoc.LoadOrDefault(master.Timetable);
        timetable.AddPeriod("上课", "08:00", "08:40");
        timetable.Save();
        return timetable.IdAt(0);
    }

    [Fact]
    public void History_CommitDedupeUndoRedo()
    {
        var s0 = Snap(("schedule/a.json", "0"));
        var s1 = Snap(("schedule/a.json", "1"));
        var s2 = Snap(("schedule/a.json", "2"));
        var history = new ScheduleHistory(10);

        history.Reset(s0);
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Null(history.Undo());
        Assert.Null(history.Redo());

        Assert.False(history.Commit(Snap(("schedule/a.json", "0"))));
        Assert.True(history.Commit(s1));
        Assert.False(history.Commit(Snap(("schedule/a.json", "1"))));
        Assert.True(history.Commit(s2));
        Assert.Equal(2, history.UndoCount);

        Assert.True(history.Undo()!.SameAs(s1));
        Assert.True(history.CanRedo);
        Assert.True(history.Undo()!.SameAs(s0));
        Assert.False(history.CanUndo);
        Assert.Null(history.Undo());

        Assert.True(history.Redo()!.SameAs(s1));
        Assert.True(history.Redo()!.SameAs(s2));
        Assert.Null(history.Redo());

        // 撤销后提交 清空重做
        Assert.True(history.Undo()!.SameAs(s1));
        var s3 = Snap(("schedule/a.json", "3"));
        Assert.True(history.Commit(s3));
        Assert.False(history.CanRedo);
        Assert.Null(history.Redo());
    }

    [Fact]
    public void History_Capacity_DropsOldestUndo()
    {
        var history = new ScheduleHistory(2);
        history.Reset(Snap(("f", "0")));
        history.Commit(Snap(("f", "1")));
        history.Commit(Snap(("f", "2")));
        history.Commit(Snap(("f", "3")));
        Assert.Equal(2, history.UndoCount);

        Assert.True(history.Undo()!.SameAs(Snap(("f", "2"))));
        Assert.True(history.Undo()!.SameAs(Snap(("f", "1"))));
        Assert.Null(history.Undo());
    }

    [Fact]
    public void History_EachCommitIsOneStep()
    {
        var history = new ScheduleHistory(10);
        history.Reset(Snap(("f", "0")));

        Assert.True(history.Commit(Snap(("f", "1"))));
        Assert.True(history.Commit(Snap(("f", "2"))));
        Assert.True(history.Commit(Snap(("f", "3"))));
        Assert.Equal(3, history.UndoCount);

        Assert.True(history.Undo()!.SameAs(Snap(("f", "2"))));
        Assert.True(history.Undo()!.SameAs(Snap(("f", "1"))));
        Assert.True(history.Undo()!.SameAs(Snap(("f", "0"))));
    }

    [Fact]
    public void Snapshot_SameAs_DetectsKeyAndValueDifferences()
    {
        var a = Snap(("course/x.json", "1"), ("schedule/m.json", "m"));
        Assert.True(a.SameAs(Snap(("schedule/m.json", "m"), ("course/x.json", "1"))));
        Assert.False(a.SameAs(Snap(("course/x.json", "1"))));
        Assert.False(a.SameAs(Snap(("course/x.json", "2"), ("schedule/m.json", "m"))));
        Assert.False(a.SameAs(Snap(("course/x.json", "1"), ("schedule/other.json", "m"))));
    }

    [Fact]
    public void Snapshot_ResolvePath_MapsTypes()
    {
        Assert.Equal(ScheduleStore.MasterPath("总档案-1"), ScheduleSnapshots.ResolvePath("schedule/总档案-1.json"));
        Assert.Equal(ScheduleStore.SubPath("course", "课表-1"), ScheduleSnapshots.ResolvePath("course/课表-1.json"));
        Assert.Equal(ScheduleStore.SubPath("timetable", "时间表-1"), ScheduleSnapshots.ResolvePath("timetable/时间表-1.json"));
        Assert.Null(ScheduleSnapshots.ResolvePath("naked"));
        Assert.Null(ScheduleSnapshots.ResolvePath("course/"));
        Assert.Null(ScheduleSnapshots.ResolvePath("/x.json"));
    }

    [Fact]
    public void CaptureAndRestore_UndoesCourseEdit()
    {
        var master = new ScheduleProfile { Name = "快照测试-" + Guid.NewGuid().ToString("N")[..8] };
        Assert.True(master.RepairBindings());
        master.Save();
        var periodId = SeedPeriod(master);

        var course = CourseDoc.LoadOrDefault(master.Course);
        course.SetCell(periodId, "monday", "数学");
        course.Save();

        var snapshot = ScheduleSnapshots.Capture(master.Name);
        Assert.Contains($"schedule/{master.Name}.json", snapshot.Files.Keys);
        Assert.Contains($"course/{master.Course}.json", snapshot.Files.Keys);
        Assert.Contains($"timetable/{master.Timetable}.json", snapshot.Files.Keys);
        Assert.Contains($"subject/{master.Subject}.json", snapshot.Files.Keys);
        Assert.Contains($"roster/{master.Roster}.json", snapshot.Files.Keys);
        Assert.Contains($"duty/{master.Duty}.json", snapshot.Files.Keys);

        course.SetCell(periodId, "monday", "语文");
        course.Save();
        Assert.Equal("语文", CourseDoc.LoadOrDefault(master.Course).GetCell(periodId, "monday"));

        ScheduleSnapshots.Restore(snapshot);
        Assert.Equal("数学", CourseDoc.LoadOrDefault(master.Course).GetCell(periodId, "monday"));
        Assert.True(ScheduleSnapshots.Capture(master.Name).SameAs(snapshot));
    }

    [Fact]
    public void ExportImportBundle_PreservesDocsAndPlans()
    {
        var master = new ScheduleProfile { Name = "导出测试-" + Guid.NewGuid().ToString("N")[..8] };
        Assert.True(master.RepairBindings());
        var timetable = TimetableDoc.LoadOrDefault(master.Timetable);
        timetable.AddPeriod("上课", "08:00", "08:40");
        timetable.Periods[0]["start"] = "08:10";
        timetable.Save();
        var periodId = timetable.IdAt(0);

        var course = CourseDoc.LoadOrDefault(master.Course);
        course.SetCell(periodId, "tuesday", "数学");
        course.Save();

        // 额外计划
        var planName = ScheduleStore.NextSubName("course");
        var plan = new CourseDoc { Name = planName, Timetable = master.Timetable };
        plan.SetCell(periodId, "wednesday", "物理");
        plan.Save();
        master.AddPlan(planName);
        master.Save();

        var bundle = master.ExportBundle();
        Assert.True(ScheduleBackupService.IsBundle(bundle));
        Assert.Equal("glimpseon-schedule-bundle", bundle["kind"]!.GetValue<string>());
        Assert.NotNull(bundle["subs"]!["course"]);
        Assert.NotNull(bundle["plans"]![planName]);

        var importedName = ScheduleStore.NextMasterName();
        var imported = ScheduleProfile.ImportBundle(bundle, importedName);
        Assert.Equal(importedName, imported.Name);
        Assert.NotEqual(master.Course, imported.Course);
        Assert.NotEqual(master.Timetable, imported.Timetable);
        Assert.Equal("08:10", TimetableDoc.LoadOrDefault(imported.Timetable).Periods[0]["start"]!.GetValue<string>());
        Assert.Equal("数学", CourseDoc.LoadOrDefault(imported.Course).GetCell(periodId, "tuesday"));
        Assert.Contains(importedName, ScheduleStore.ListMasters());
        Assert.True(imported.AllPlanNames().Count >= 2);

        // 非法引用列表仍指向导入后的课表
        Assert.Contains(imported.Course, imported.AllPlanNames());
    }

    [Fact]
    public void Backup_CreateListRestore_AndAutoInterval()
    {
        var master = new ScheduleProfile { Name = "备份测试-" + Guid.NewGuid().ToString("N")[..8] };
        Assert.True(master.RepairBindings());
        master.Save();
        var periodId = SeedPeriod(master);
        var course = CourseDoc.LoadOrDefault(master.Course);
        course.SetCell(periodId, "friday", "化学");
        course.Save();

        var now = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Local);
        var path = ScheduleBackupService.CreateBackup(master, ScheduleBackupService.ReasonManual, now);
        Assert.True(File.Exists(path));

        var list = ScheduleBackupService.ListBackups(master.Name);
        Assert.Single(list);
        Assert.Equal(master.Name, list[0].Master);
        Assert.Equal(ScheduleBackupService.ReasonManual, list[0].Reason);
        Assert.Equal(new DateTime(2026, 12, 20, 10, 0, 0), list[0].CreatedAt);

        // 恢复为新档案 不改动原档
        var restored = ScheduleBackupService.RestoreBackup(path);
        Assert.NotEqual(master.Name, restored.Name);
        Assert.Equal("化学", CourseDoc.LoadOrDefault(restored.Course).GetCell(periodId, "friday"));

        // 自动备份节流
        var fresh = "自动备份测试-" + Guid.NewGuid().ToString("N")[..8];
        var autoMaster = new ScheduleProfile { Name = fresh };
        Assert.True(autoMaster.RepairBindings());
        autoMaster.Save();

        var first = ScheduleBackupService.AutoBackupIfDue(autoMaster, now);
        Assert.NotNull(first);
        Assert.Equal(ScheduleBackupService.ReasonAuto, ScheduleBackupService.ListBackups(fresh)[0].Reason);
        Assert.Null(ScheduleBackupService.AutoBackupIfDue(autoMaster, now.AddMinutes(5)));
        Assert.Null(ScheduleBackupService.AutoBackupIfDue(autoMaster, now.AddMinutes(9)));
        var second = ScheduleBackupService.AutoBackupIfDue(autoMaster, now.AddMinutes(10));
        Assert.NotNull(second);
        Assert.Equal(2, ScheduleBackupService.ListBackups(fresh).Count);
        Assert.True(ScheduleBackupService.ListBackups(fresh)[0].CreatedAt >= ScheduleBackupService.ListBackups(fresh)[1].CreatedAt);

        // 保留上限清理 仅留最新
        ScheduleBackupService.Prune(keep: 1);
        Assert.Single(ScheduleBackupService.ListBackups());
    }

    [Fact]
    public void Backup_RejectsInvalidContent()
    {
        var dir = Path.Combine(TestEnvironment.Root, "data", "temp");
        Directory.CreateDirectory(dir);
        var bad = Path.Combine(dir, "bad-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(bad, "{\"hello\":1}");
        Assert.Throws<InvalidDataException>(() => ScheduleBackupService.RestoreBackup(bad));

        var garbage = Path.Combine(dir, "garbage-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(garbage, "not-json");
        Assert.ThrowsAny<Exception>(() => ScheduleBackupService.RestoreBackup(garbage));
    }
}
