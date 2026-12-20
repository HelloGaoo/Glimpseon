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
using System.Runtime.CompilerServices;

namespace Glimpseon.Tests;

internal static class TestEnvironment
{
    public static string Root { get; }

    static TestEnvironment()
    {
        Root = Path.Combine(Path.GetTempPath(), "glimpseon-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "data"));
        Directory.CreateDirectory(Path.Combine(Root, "config"));
        // 避免 Paths 初始化期告警回环
        File.WriteAllText(Path.Combine(Root, "record.json"), "{\"version\":\"1.0.0\",\"build_date\":\"test\"}");
    }

    // 先于 Paths 静态构造
    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("Glimpseon_PackageRoot", Root);
        Environment.SetEnvironmentVariable("Glimpseon_AppDir", Root);
    }
}
