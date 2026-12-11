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

// 通知尺寸
using Avalonia.Media;
using Glimpseon.UI;

namespace Glimpseon.Core;

public static class NotificationLayout
{
    // 基准字号
    public static double BaseFont(string mode, double height)
    {
        var (ratio, min, maxRatio) = mode switch
        {
            "near" => (0.020, 16.0, 0.028),
            "far" => (0.043, 28.0, 0.055),
            _ => (0.030, 20.0, 0.040),
        };
        return Math.Max(min, Math.Min(height * ratio, height * maxRatio));
    }

    public static double Title(double b) => b;

    public static double Body(double b) => b * 0.8;

    public static double Meta(double b) => Math.Max(16, b * 0.62);

    public static double Metric(double b) => b * 1.85;

    // 全屏字号
    public static double FullscreenTitle(double b) => b * 1.7;

    public static double FullscreenMetric(double b) => b * 3.3;

    public static double Icon(double b) => b * 1.6;

    public static double Button(double b) => Math.Max(44, b * 1.4);

    public static double Gap(double b) => Math.Max(24, b * 0.75);

    // 全屏尺寸
    public static (double StatusH, double ActionH) Fullscreen(double b)
    {
        var status = Math.Max(2.0 * b, 56);
        var action = 2.15 * b;
        return (status, action);
    }

    // 角标宽
    public static double CornerWidth(double screenWidth, double b)
    {
        var target = Math.Clamp(screenWidth * 0.34, 420, 720);
        return Math.Max(360, Math.Min(screenWidth - 32, target));
    }

    // 横幅高
    public static double BannerHeight(double screenHeight) =>
        Math.Clamp(screenHeight * 0.09, 88, 160);
}

public static class NotificationPalette
{
    public static Color Accent() => Common.ParseAccentColor(Config.ThemeColor.Value);

    public static Color Severity(NotificationSeverity severity)
    {
        return severity switch
        {
            NotificationSeverity.Success => Color.Parse("#6CCB5F"),
            NotificationSeverity.Warning => Color.Parse("#F5B94A"),
            NotificationSeverity.Error or NotificationSeverity.Critical => Color.Parse("#E5484D"),
            _ => Accent(),
        };
    }

    public static Color SeveritySurface(NotificationSeverity severity, bool dark)
    {
        var c = Severity(severity);
        return Color.FromArgb(dark ? (byte)38 : (byte)24, c.R, c.G, c.B);
    }

    // 自定义底色
    public static Color CardBackground(bool dark, string bgColor, int alpha)
    {
        if (!string.IsNullOrWhiteSpace(bgColor)
            && !string.Equals(bgColor, "#000000", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var c = Color.Parse(bgColor);
                return Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), c.R, c.G, c.B);
            }
            catch
            {
                // 回退主题
            }
        }
        return dark ? Color.FromArgb(242, 32, 32, 32) : Color.FromArgb(242, 250, 250, 250);
    }

    // 云母层
    // 卡面层
    public static Color CardLayer(bool dark) =>
        dark ? Color.FromArgb(238, 30, 30, 32) : Color.FromArgb(240, 248, 248, 250);

    // 不透明横幅
    public static Color BannerSurface(bool dark) =>
        dark ? Color.FromRgb(26, 26, 28) : Color.FromRgb(248, 248, 250);

    public static string SeverityLabel(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Success => "完成",
        NotificationSeverity.Warning => "预警",
        NotificationSeverity.Error => "错误",
        NotificationSeverity.Critical => "紧急",
        _ => "提示",
    };
}
