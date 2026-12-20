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

// 勿扰与弹窗测试
using Glimpseon.Core;
using Xunit;

namespace Glimpseon.Tests;

public class NotificationDndTests
{
    [Theory]
    [InlineData("Microsoft.QuietHoursProfile.PriorityOnly", true)]
    [InlineData("Microsoft.QuietHoursProfile.AlarmsOnly", true)]
    [InlineData("Microsoft.QuietHoursProfile.Unrestricted", false)]
    [InlineData("microsoft.quiethoursprofile.unrestricted", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Dnd_ProfileClassification(string? profile, bool restricted)
    {
        Assert.Equal(restricted, SystemDnd.IsRestricted(profile));
    }

    [Fact]
    public void Dnd_ReadActiveProfile_ReturnsProfile()
    {
        var profile = SystemDnd.ReadActiveProfile();
        Assert.False(string.IsNullOrWhiteSpace(profile));
    }

    [Fact]
    public void CornerMode_DefaultsToSystem()
    {
        Assert.Equal("system", Config.NotificationCornerMode.DefaultValue);
        var old = Config.NotificationCornerMode.Value;
        try
        {
            Config.NotificationCornerMode.Value = "builtin";
            Assert.Equal("builtin", Config.NotificationCornerMode.Value);
            Config.NotificationCornerMode.Value = "invalid";
            Assert.Equal("system", Config.NotificationCornerMode.Value);
        }
        finally
        {
            Config.NotificationCornerMode.Value = old;
        }
    }

    [Fact]
    public void CornerWidth_IsCompact()
    {
        Assert.Equal(420, NotificationLayout.CornerWidth(1920));
        Assert.Equal(420, NotificationLayout.CornerWidth(2560));
        Assert.Equal(320, NotificationLayout.CornerWidth(1366));
        Assert.Equal(320, NotificationLayout.CornerWidth(1024));
        Assert.True(NotificationLayout.CornerWidth(300) <= 300);
    }
}
