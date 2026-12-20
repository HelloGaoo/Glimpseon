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

// 课表历史快照
using System.Text.Json.Nodes;

namespace Glimpseon.Core;

public sealed class ScheduleSnapshot
{
    public IReadOnlyDictionary<string, string> Files { get; }

    public ScheduleSnapshot(IEnumerable<KeyValuePair<string, string>> files)
    {
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in files)
        {
            sorted[key] = value;
        }
        Files = sorted;
    }

    public bool SameAs(ScheduleSnapshot other)
    {
        if (Files.Count != other.Files.Count)
        {
            return false;
        }
        foreach (var (key, value) in Files)
        {
            if (!other.Files.TryGetValue(key, out var otherValue) || otherValue != value)
            {
                return false;
            }
        }
        return true;
    }
}

public sealed class ScheduleHistory
{
    private readonly int _capacity;
    private readonly List<ScheduleSnapshot> _undo = [];
    private readonly List<ScheduleSnapshot> _redo = [];
    private ScheduleSnapshot? _current;

    public ScheduleHistory(int capacity = 40)
    {
        _capacity = Math.Max(1, capacity);
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;
    public ScheduleSnapshot? Current => _current;

    public void Reset(ScheduleSnapshot snapshot)
    {
        _undo.Clear();
        _redo.Clear();
        _current = snapshot;
    }

    // 内容去重
    public bool Commit(ScheduleSnapshot snapshot)
    {
        if (_current is not null && _current.SameAs(snapshot))
        {
            return false;
        }
        if (_current is not null)
        {
            _undo.Add(_current);
            if (_undo.Count > _capacity)
            {
                _undo.RemoveAt(0);
            }
        }
        _redo.Clear();
        _current = snapshot;
        return true;
    }

    public ScheduleSnapshot? Undo()
    {
        if (_undo.Count == 0)
        {
            return null;
        }
        var target = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (_current is not null)
        {
            _redo.Add(_current);
        }
        _current = target;
        return target;
    }

    public ScheduleSnapshot? Redo()
    {
        if (_redo.Count == 0)
        {
            return null;
        }
        var target = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        if (_current is not null)
        {
            _undo.Add(_current);
            if (_undo.Count > _capacity)
            {
                _undo.RemoveAt(0);
            }
        }
        _current = target;
        return target;
    }
}

public static class ScheduleSnapshots
{
    // 活动档案 主档+绑定分档+计划
    public static ScheduleSnapshot Capture(string masterName)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var masterPath = ScheduleStore.MasterPath(masterName);
        if (!File.Exists(masterPath))
        {
            return new ScheduleSnapshot(files);
        }
        files[$"schedule/{masterName}.json"] = File.ReadAllText(masterPath);
        var master = ScheduleProfile.Load(masterPath);
        Add("course", master.Course);
        Add("timetable", master.Timetable);
        Add("duty", master.Duty);
        Add("subject", master.Subject);
        Add("roster", master.Roster);
        foreach (var plan in master.AllPlanNames())
        {
            Add("course", plan);
        }
        return new ScheduleSnapshot(files);

        void Add(string type, string name)
        {
            if (name.Length == 0)
            {
                return;
            }
            var path = ScheduleStore.SubPath(type, name);
            if (File.Exists(path))
            {
                files[$"{type}/{name}.json"] = File.ReadAllText(path);
            }
        }
    }

    public static void Restore(ScheduleSnapshot snapshot)
    {
        foreach (var (relative, json) in snapshot.Files)
        {
            var path = ResolvePath(relative);
            if (path is null || JsonNode.Parse(json) is not JsonObject obj)
            {
                continue;
            }
            ScheduleStore.WriteJson(path, obj);
        }
    }

    public static string? ResolvePath(string relative)
    {
        var slash = relative.IndexOf('/');
        if (slash <= 0 || slash >= relative.Length - 1)
        {
            return null;
        }
        var type = relative[..slash];
        var name = Path.GetFileNameWithoutExtension(relative[(slash + 1)..]);
        if (name.Length == 0)
        {
            return null;
        }
        return type == "schedule" ? ScheduleStore.MasterPath(name) : ScheduleStore.SubPath(type, name);
    }
}
