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

// 局域网文件存储
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Glimpseon.Core;

internal sealed class LanStoreException : Exception
{
    public int StatusCode { get; }
    public long Received { get; }

    public LanStoreException(int statusCode, string message, long received = -1) : base(message)
    {
        StatusCode = statusCode;
        Received = received;
    }
}

internal sealed record LanFileItem(string Name, long Size, DateTime ModifiedUtc);

internal sealed record UploadStatusInfo(string Id, string Name, long Size, long Received);

internal sealed record CompletedUpload(string Name, long Size, bool Renamed);

internal sealed class LanFileStore
{
    public const int ChunkSize = 4 * 1024 * 1024;
    public const long MaxFileBytes = 2L * 1024 * 1024 * 1024;
    public const long QuotaBytes = 10L * 1024 * 1024 * 1024;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    private const int MaxSegments = 12;
    private const int MaxSegmentLength = 120;
    private const int MaxNameLength = 240;
    private const long MinFreeDiskBytes = 256L * 1024 * 1024;

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sessionLocks = new(StringComparer.Ordinal);
    private readonly string _inboxRoot;
    private readonly string _inboxRootWithSep;
    private long _lastCleanupTicks;

    public string Root { get; }
    public string InboxDir { get; }
    public string UploadsDir { get; }
    public long MaxFile { get; }
    public long Quota { get; }
    public TimeSpan FileRetention { get; }

    public LanFileStore(string? root = null, long maxFileBytes = MaxFileBytes, long quotaBytes = QuotaBytes, TimeSpan? retention = null)
    {
        Root = Path.GetFullPath(root ?? Paths.DataLan);
        InboxDir = Path.Combine(Root, "inbox");
        UploadsDir = Path.Combine(Root, ".uploads");
        _inboxRoot = Path.GetFullPath(InboxDir);
        _inboxRootWithSep = _inboxRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        MaxFile = maxFileBytes;
        Quota = quotaBytes;
        FileRetention = retention ?? Retention;
        EnsureDirs();
    }

    public void EnsureDirs()
    {
        Directory.CreateDirectory(InboxDir);
        Directory.CreateDirectory(UploadsDir);
    }

    public void Maintenance()
    {
        EnsureDirs();
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastCleanupTicks);
        if (now - last < 600_000 || Interlocked.CompareExchange(ref _lastCleanupTicks, now, last) != last)
        {
            return;
        }
        try
        {
            CleanupNow();
        }
        catch (Exception e)
        {
            Log.Debug($"[局域网] 清理失败: {e.Message}");
        }
    }

    private void CleanupNow()
    {
        var now = DateTime.UtcNow;
        if (Directory.Exists(InboxDir))
        {
            foreach (var file in Directory.EnumerateFiles(InboxDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (now - File.GetLastWriteTimeUtc(file) > FileRetention)
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // 忽略单文件
                }
            }
            RemoveEmptyDirs(InboxDir);
        }
        if (!Directory.Exists(UploadsDir))
        {
            return;
        }
        foreach (var file in Directory.EnumerateFiles(UploadsDir))
        {
            try
            {
                if (now - File.GetLastWriteTimeUtc(file) > TimeSpan.FromHours(24))
                {
                    File.Delete(file);
                    _sessionLocks.TryRemove(Path.GetFileNameWithoutExtension(file), out _);
                }
            }
            catch
            {
                // 忽略单文件
            }
        }
    }

    private static void RemoveEmptyDirs(string root)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                }
            }
        }
        catch
        {
            // 忽略
        }
    }

    public static string SanitizeName(string? raw)
    {
        var text = (raw ?? "").Replace('\\', '/').Trim();
        if (text.Length == 0)
        {
            return "file";
        }
        var segments = new List<string>();
        foreach (var part in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }
            if (part == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
                continue;
            }
            var clean = SanitizeSegment(part);
            if (clean.Length > 0)
            {
                segments.Add(clean);
            }
        }
        if (segments.Count == 0)
        {
            return "file";
        }
        if (segments.Count > MaxSegments)
        {
            segments = segments.Skip(segments.Count - MaxSegments).ToList();
        }
        while (segments.Count > 1 && string.Join('/', segments).Length > MaxNameLength)
        {
            segments.RemoveAt(0);
        }
        return string.Join('/', segments);
    }

    private static string SanitizeSegment(string segment)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(segment.Length);
        foreach (var c in segment)
        {
            sb.Append(char.IsControl(c) || invalid.Contains(c) ? '_' : c);
        }
        var text = sb.ToString().Trim().TrimEnd('.', ' ');
        if (text.Length == 0)
        {
            return "";
        }
        var stem = Path.GetFileNameWithoutExtension(text);
        if (IsReservedName(stem))
        {
            text = "_" + text;
        }
        if (text.Length > MaxSegmentLength)
        {
            var ext = Path.GetExtension(text);
            if (ext.Length > 20)
            {
                ext = "";
            }
            text = text[..(MaxSegmentLength - ext.Length)] + ext;
        }
        return text;
    }

    private static bool IsReservedName(string name)
    {
        var upper = name.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL")
        {
            return true;
        }
        return upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
               && upper[3] is >= '1' and <= '9';
    }

    public string? ResolveInboxPath(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        var clean = SanitizeName(name);
        var full = Path.GetFullPath(Path.Combine(InboxDir, clean.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(_inboxRootWithSep, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    public List<LanFileItem> ListInbox()
    {
        var list = new List<LanFileItem>();
        if (!Directory.Exists(InboxDir))
        {
            return list;
        }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        foreach (var file in Directory.EnumerateFiles(InboxDir, "*", options))
        {
            try
            {
                var info = new FileInfo(file);
                var name = Path.GetRelativePath(InboxDir, file).Replace('\\', '/');
                list.Add(new LanFileItem(name, info.Length, info.LastWriteTimeUtc));
            }
            catch
            {
                // 忽略失效项
            }
        }
        return list.OrderByDescending(f => f.ModifiedUtc).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public long InboxBytes()
    {
        long total = 0;
        foreach (var item in ListInbox())
        {
            total += item.Size;
        }
        return total;
    }

    public UploadStatusInfo InitUpload(string? name, long size)
    {
        if (size < 0 || size > MaxFile)
        {
            throw new LanStoreException(413, $"文件超过单文件上限 {FormatSize(MaxFile)}");
        }
        var relative = SanitizeName(name);
        lock (_gate)
        {
            Maintenance();
            if (InboxBytes() + size > Quota)
            {
                throw new LanStoreException(507, $"收件箱空间不足（上限 {FormatSize(Quota)}）");
            }
        }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Root) ?? Root);
            if (drive.IsReady && drive.AvailableFreeSpace < size + MinFreeDiskBytes)
            {
                throw new LanStoreException(507, "电脑磁盘剩余空间不足");
            }
        }
        catch (LanStoreException)
        {
            throw;
        }
        catch
        {
            // 磁盘信息
        }
        var id = Guid.NewGuid().ToString("N");
        File.WriteAllText(MetaPath(id), JsonSerializer.Serialize(new Meta(relative, size)), new UTF8Encoding(false));
        using (File.Create(PartPath(id)))
        {
            // 分片占位
        }
        return new UploadStatusInfo(id, relative, size, 0);
    }

    public UploadStatusInfo? GetUploadStatus(string id)
    {
        if (!IsValidId(id))
        {
            return null;
        }
        var meta = ReadMeta(id);
        if (meta is null)
        {
            return null;
        }
        var part = PartPath(id);
        var received = File.Exists(part) ? new FileInfo(part).Length : 0;
        return new UploadStatusInfo(id, meta.Name, meta.Size, Math.Min(received, meta.Size));
    }

    public async Task<UploadStatusInfo> AppendChunkAsync(string id, long offset, Stream body, CancellationToken ct = default)
    {
        if (!IsValidId(id))
        {
            throw new LanStoreException(404, "上传会话不存在");
        }
        var gate = _sessionLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var meta = ReadMeta(id) ?? throw new LanStoreException(404, "上传会话不存在");
            var part = PartPath(id);
            var current = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (offset != current)
            {
                throw new LanStoreException(409, "上传偏移不匹配", current);
            }
            if (offset > meta.Size)
            {
                throw new LanStoreException(413, "超过声明文件大小", current);
            }
            await using var fs = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            fs.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[64 * 1024];
            long total = 0;
            while (true)
            {
                var read = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                if (offset + total + read > meta.Size)
                {
                    fs.Flush();
                    throw new LanStoreException(413, "超过声明文件大小", offset + total);
                }
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                total += read;
            }
            fs.SetLength(offset + total);
            await fs.FlushAsync(ct).ConfigureAwait(false);
            return new UploadStatusInfo(id, meta.Name, meta.Size, offset + total);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<CompletedUpload> CompleteUploadAsync(string id, CancellationToken ct = default)
    {
        if (!IsValidId(id))
        {
            throw new LanStoreException(404, "上传会话不存在");
        }
        var gate = _sessionLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var meta = ReadMeta(id) ?? throw new LanStoreException(404, "上传会话不存在");
            var part = PartPath(id);
            var current = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (current != meta.Size)
            {
                throw new LanStoreException(409, "上传尚未完成", current);
            }
            lock (_gate)
            {
                if (InboxBytes() + meta.Size > Quota)
                {
                    throw new LanStoreException(507, $"收件箱空间不足（上限 {FormatSize(Quota)}）");
                }
            }
            var (targetFull, relative) = UniqueTarget(meta.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFull)!);
            File.Move(part, targetFull, false);
            TryDelete(MetaPath(id));
            return new CompletedUpload(relative, meta.Size, !string.Equals(relative, meta.Name, StringComparison.Ordinal));
        }
        finally
        {
            gate.Release();
            _sessionLocks.TryRemove(id, out _);
        }
    }

    public void CancelUpload(string id)
    {
        if (!IsValidId(id))
        {
            return;
        }
        TryDelete(PartPath(id));
        TryDelete(MetaPath(id));
    }

    public int ClearInbox()
    {
        var count = 0;
        if (!Directory.Exists(InboxDir))
        {
            return 0;
        }
        foreach (var file in Directory.EnumerateFiles(InboxDir, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.Delete(file);
                count++;
            }
            catch
            {
                // 忽略单文件
            }
        }
        RemoveEmptyDirs(InboxDir);
        return count;
    }

    public bool DeleteInbox(string? name)
    {
        var full = ResolveInboxPath(name);
        if (full is null || !File.Exists(full))
        {
            return false;
        }
        File.Delete(full);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir) && !string.Equals(dir, _inboxRoot, StringComparison.OrdinalIgnoreCase))
        {
            RemoveEmptyDirs(_inboxRoot);
        }
        return true;
    }

    private (string FullPath, string Relative) UniqueTarget(string relative)
    {
        var clean = SanitizeName(relative);
        var dirPart = Path.GetDirectoryName(clean)?.Replace('/', Path.DirectorySeparatorChar) ?? "";
        var filePart = Path.GetFileName(clean);
        var stem = Path.GetFileNameWithoutExtension(filePart);
        var ext = Path.GetExtension(filePart);
        var directory = dirPart.Length == 0 ? _inboxRoot : Path.Combine(_inboxRoot, dirPart);
        var dirRelative = dirPart.Length == 0 ? "" : dirPart.Replace(Path.DirectorySeparatorChar, '/') + "/";
        for (var i = 0; i < 10000; i++)
        {
            var name = i == 0 ? filePart : $"{stem} ({i}){ext}";
            var full = Path.GetFullPath(Path.Combine(directory, name));
            if (!full.StartsWith(_inboxRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new LanStoreException(400, "文件名无效");
            }
            if (!File.Exists(full) && !Directory.Exists(full))
            {
                return (full, dirRelative + name);
            }
        }
        throw new LanStoreException(409, "同名文件过多");
    }

    private string MetaPath(string id) => Path.Combine(UploadsDir, id + ".json");
    private string PartPath(string id) => Path.Combine(UploadsDir, id + ".part");

    private Meta? ReadMeta(string id)
    {
        try
        {
            var path = MetaPath(id);
            return File.Exists(path) ? JsonSerializer.Deserialize<Meta>(File.ReadAllText(path, Encoding.UTF8)) : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsValidId(string id) =>
        id.Length == 32 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 忽略
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.#} MB",
        _ => $"{bytes / 1073741824.0:0.##} GB",
    };

    private sealed record Meta(string Name, long Size);
}
