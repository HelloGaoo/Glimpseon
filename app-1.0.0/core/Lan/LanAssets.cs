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

// 局域网静态资源
using System.Reflection;
using System.Text;

namespace Glimpseon.Core;

internal static class LanAssets
{
    private static readonly Assembly Asm = typeof(LanAssets).Assembly;
    private static readonly string[] Names = Asm.GetManifestResourceNames();

    public static byte[] ReadBytes(string fileName)
    {
        var name = Names.FirstOrDefault(n => n.EndsWith("wwwroot." + fileName, StringComparison.OrdinalIgnoreCase)
                                             || n.EndsWith("wwwroot/" + fileName, StringComparison.OrdinalIgnoreCase)
                                             || n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            throw new FileNotFoundException($"缺少嵌入资源: {fileName}");
        }
        using var stream = Asm.GetManifestResourceStream(name) ?? throw new FileNotFoundException($"缺少嵌入资源: {fileName}");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public static string ReadText(string fileName) => Encoding.UTF8.GetString(ReadBytes(fileName));
}
