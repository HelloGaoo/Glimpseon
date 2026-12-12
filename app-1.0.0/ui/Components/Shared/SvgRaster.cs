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

// SvgRaster
using Avalonia.Media.Imaging;
using Glimpseon.Core;
using SkiaSharp;
using Svg.Skia;

namespace Glimpseon.UI;

// SVG 栅格化
internal static class SvgRaster
{
    private static readonly Dictionary<(string Path, int Height), Bitmap?> Cache = new();

    public static Bitmap? Render(string path, double displayHeight)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }
        var height = Math.Max(1, (int)Math.Ceiling(displayHeight * 2));
        var key = (path, height);
        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        Bitmap? bitmap = null;
        try
        {
            using var svg = new SKSvg();
            var picture = svg.Load(path);
            if (picture is not null)
            {
                var cull = picture.CullRect;
                if (cull.Width > 0 && cull.Height > 0)
                {
                    var factor = height / cull.Height;
                    var width = Math.Max(1, (int)Math.Ceiling(cull.Width * factor));
                    using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
                    var canvas = surface.Canvas;
                    canvas.Clear(SKColors.Transparent);
                    canvas.Scale((float)factor, (float)factor);
                    canvas.Translate(-cull.Left, -cull.Top);
                    canvas.DrawPicture(picture);
                    canvas.Flush();
                    using var image = surface.Snapshot();
                    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                    if (data is not null)
                    {
                        using var stream = new MemoryStream(data.ToArray());
                        bitmap = new Bitmap(stream);
                    }
                }
            }
        }
        catch (Exception e)
        {
            Log.Warning($"[SVG] 栅格化失败 {Path.GetFileName(path)}: {e.Message}");
        }
        Cache[key] = bitmap;
        return bitmap;
    }
}
