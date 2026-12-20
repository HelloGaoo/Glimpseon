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

// 组件定义契约
using System.Text.Json;

namespace Glimpseon.Core;

public enum ResizeMode
{
    Fixed,
    Horizontal,
    Vertical,
    Free,
}

public sealed class ComponentDefinition
{
    public double DefaultWidth => DefaultWidthPx > 0 ? DefaultWidthPx : DefaultWidthCells * 110.0;
    public double DefaultHeight => DefaultHeightPx > 0 ? DefaultHeightPx : DefaultHeightCells * 110.0;
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Category { get; init; } = "";
    public string Icon { get; init; } = "";
    public string Description { get; init; } = "";
    public int MinWidthCells { get; init; } = 1;
    public int MinHeightCells { get; init; } = 1;
    public int DefaultWidthCells { get; init; } = 2;
    /// <summary>默认像素宽</summary>
    public int DefaultWidthPx { get; init; }
    /// <summary>默认像素高</summary>
    public int DefaultHeightPx { get; init; }
    public int DefaultHeightCells { get; init; } = 2;
    public ResizeMode ResizeMode { get; init; } = ResizeMode.Free;
    public JsonElement? DefaultConfig { get; init; }
}
