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

// 插件 API 契约
namespace Glimpseon.Core;

public static class PluginApi
{
    public const int HostApiVersion = 2;

    // 0=未登记 视为兼容
    public static bool IsCompatible(int apiVersion) => apiVersion == 0 || apiVersion == HostApiVersion;

    // 事件名
    public const string EventTimeTick = "TimeTick";
    public const string EventCourseChanged = "CourseChanged";
    public const string EventClassStateChanged = "ClassStateChanged";
    public const string EventAppClosing = "AppClosing";
}
