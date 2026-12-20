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

// 局域网文件分享
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Glimpseon.Core;

public sealed record LanShareInfo(string Name, string Url, long Size, bool IsDirectory, DateTime ExpiresUtc);

internal sealed class LanShareStore
{
    public sealed record ShareRecord(string Token, string Path, string Name, bool IsDirectory, long Size, DateTime ExpiresUtc);

    private readonly object _gate = new();
    private readonly string _file;

    public TimeSpan Ttl { get; }

    public LanShareStore(string? root = null, TimeSpan? ttl = null)
    {
        var dir = Path.GetFullPath(root ?? Paths.DataLan);
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "shares.json");
        Ttl = ttl ?? TimeSpan.FromHours(24);
    }

    public List<ShareRecord> Create(IEnumerable<string> paths, TimeSpan? ttl = null)
    {
        var now = DateTime.UtcNow;
        var expire = now.Add(ttl ?? Ttl);
        var created = new List<ShareRecord>();
        lock (_gate)
        {
            var items = Load();
            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }
                var full = System.IO.Path.GetFullPath(raw);
                var isDir = Directory.Exists(full);
                if (!isDir && !File.Exists(full))
                {
                    continue;
                }
                var name = System.IO.Path.GetFileName(full.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
                if (name.Length == 0)
                {
                    name = isDir ? "share" : "file";
                }
                long size;
                if (isDir)
                {
                    try
                    {
                        size = Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                    }
                    catch
                    {
                        size = 0;
                    }
                }
                else
                {
                    size = new FileInfo(full).Length;
                }
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
                var record = new ShareRecord(token, full, name, isDir, size, expire);
                items.Add(record);
                created.Add(record);
            }
            if (created.Count > 0)
            {
                Save(items);
            }
        }
        return created;
    }

    public ShareRecord? Resolve(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length != 24 || !token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            return null;
        }
        lock (_gate)
        {
            var items = Load();
            var hit = items.FirstOrDefault(s => string.Equals(s.Token, token, StringComparison.Ordinal));
            if (hit is null)
            {
                return null;
            }
            if (hit.ExpiresUtc <= DateTime.UtcNow)
            {
                items.Remove(hit);
                Save(items);
                return null;
            }
            return hit;
        }
    }

    public List<ShareRecord> List()
    {
        lock (_gate)
        {
            var items = Load();
            var expired = items.RemoveAll(s => s.ExpiresUtc <= DateTime.UtcNow);
            if (expired > 0)
            {
                Save(items);
            }
            return items.OrderByDescending(s => s.ExpiresUtc).ToList();
        }
    }

    public bool Revoke(string token)
    {
        lock (_gate)
        {
            var items = Load();
            var removed = items.RemoveAll(s => string.Equals(s.Token, token, StringComparison.Ordinal));
            if (removed > 0)
            {
                Save(items);
            }
            return removed > 0;
        }
    }

    private List<ShareRecord> Load()
    {
        try
        {
            if (!File.Exists(_file))
            {
                return [];
            }
            var list = JsonSerializer.Deserialize<List<ShareRecord>>(File.ReadAllText(_file, Encoding.UTF8));
            return (list ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Token) && !string.IsNullOrWhiteSpace(s.Path)).ToList();
        }
        catch (Exception e)
        {
            Log.Debug($"[局域网] 分享记录读取失败: {e.Message}");
            return [];
        }
    }

    private void Save(List<ShareRecord> items)
    {
        try
        {
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(tmp, _file, true);
        }
        catch (Exception e)
        {
            Log.Warning($"[局域网] 分享记录保存失败: {e.Message}");
        }
    }
}
