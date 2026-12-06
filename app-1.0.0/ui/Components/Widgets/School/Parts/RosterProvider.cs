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

// RosterProvider
using Glimpseon.Core;

namespace Glimpseon.UI;

/// <summary>活动总档案花名册名单</summary>
public static class RosterProvider
{
    private static readonly string[] PreviewNames = { "张三", "李四", "王五", "赵六", "钱七", "孙八" };

    public static List<string> GetNames()
    {
        if (PreviewSamples.Active)
        {
            return PreviewNames.ToList();
        }
        try
        {
            ScheduleStore.EnsureDefaults();
            var master = ScheduleStore.LoadMaster(ActiveProfileItem().Value);
            if (master.Roster.Length == 0)
            {
                return [];
            }
            var doc = RosterDoc.LoadOrDefault(master.Roster);
            var names = new List<string>();
            foreach (var row in doc.Rows)
            {
                var name = row["name"]?.GetValue<string>()?.Trim() ?? "";
                if (name.Length > 0)
                {
                    names.Add(name);
                }
            }
            return names;
        }
        catch (Exception e)
        {
            Log.Warning($"[点名] 花名册读取失败: {e.Message}");
            return [];
        }
    }

    // 与课表来源保持一致
    private static ConfigItem<string> ActiveProfileItem() => Config.ProfileSource.Value switch
    {
        "classisland" => Config.ScheduleProfileCi,
        "classwidgets" => Config.ScheduleProfileCw,
        _ => Config.ScheduleProfile,
    };
}
