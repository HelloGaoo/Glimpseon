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

// 局域网测试
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Glimpseon.Core;
using Xunit;

namespace Glimpseon.Tests;

public class LanTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.3.4", true)]
    [InlineData("172.31.255.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.20", true)]
    [InlineData("169.254.1.2", true)]
    [InlineData("100.64.1.5", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("1.1.1.1", false)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    public void Auth_ClassifiesLanClients(string ip, bool expected)
    {
        Assert.Equal(expected, LanAuth.IsLanClient(IPAddress.Parse(ip)));
        Assert.False(LanAuth.IsLanClient(null));
    }

    [Fact]
    public void Auth_LocksOutAfterRepeatedFailures()
    {
        var remote = "test-lockout-" + Guid.NewGuid().ToString("N");
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(LanAuthResult.Unauthorized, LanAuth.Verify(remote, "000000", "123456"));
        }
        Assert.Equal(LanAuthResult.LockedOut, LanAuth.Verify(remote, "123456", "123456"));

        var other = "test-ok-" + Guid.NewGuid().ToString("N");
        Assert.Equal(LanAuthResult.Ok, LanAuth.Verify(other, "123456", "123456"));
        Assert.Equal(LanAuthResult.Unauthorized, LanAuth.Verify(other, "654321", "123456"));
        Assert.Equal(LanAuthResult.Unauthorized, LanAuth.Verify(other, null, ""));
    }

    [Theory]
    [InlineData("../a.txt", "a.txt")]
    [InlineData("dir/../x.txt", "x.txt")]
    [InlineData(@"C:\temp\a?.txt", "C_/temp/a_.txt")]
    [InlineData("folder/sub/photo.png", "folder/sub/photo.png")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("name. ", "name")]
    [InlineData("", "file")]
    public void FileStore_SanitizesNames(string raw, string expected)
    {
        Assert.Equal(expected, LanFileStore.SanitizeName(raw));
    }

    [Fact]
    public async Task FileStore_ChunkedUpload_ResumesAndRenames()
    {
        var root = TempDir();
        try
        {
            var store = new LanFileStore(root);
            var session = store.InitUpload("docs/作业.txt", 5);
            Assert.Equal("docs/作业.txt", session.Name);

            var first = await store.AppendChunkAsync(session.Id, 0, new MemoryStream("he"u8.ToArray()));
            Assert.Equal(2, first.Received);
            await Assert.ThrowsAsync<LanStoreException>(() => store.AppendChunkAsync(session.Id, 1, new MemoryStream("x"u8.ToArray())));
            await Assert.ThrowsAsync<LanStoreException>(() => store.CompleteUploadAsync(session.Id));

            var second = await store.AppendChunkAsync(session.Id, 2, new MemoryStream("llo"u8.ToArray()));
            Assert.Equal(5, second.Received);
            var done = await store.CompleteUploadAsync(session.Id);
            Assert.Equal("docs/作业.txt", done.Name);
            Assert.False(done.Renamed);

            var path = store.ResolveInboxPath("docs/作业.txt");
            Assert.NotNull(path);
            Assert.Equal("hello", await File.ReadAllTextAsync(path!));

            var again = store.InitUpload("docs/作业.txt", 3);
            await store.AppendChunkAsync(again.Id, 0, new MemoryStream("abc"u8.ToArray()));
            var renamed = await store.CompleteUploadAsync(again.Id);
            Assert.True(renamed.Renamed);
            Assert.Equal("docs/作业 (1).txt", renamed.Name);

            var list = store.ListInbox();
            Assert.Equal(2, list.Count);
            Assert.Contains(list, f => f.Name == "docs/作业.txt" && f.Size == 5);
            Assert.Equal(8, store.InboxBytes());

            Assert.True(store.DeleteInbox("docs/作业 (1).txt"));
            Assert.Single(store.ListInbox());
            Assert.Equal(1, store.ClearInbox());
            Assert.Empty(store.ListInbox());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task FileStore_EnforcesLimits()
    {
        var root = TempDir();
        try
        {
            var small = new LanFileStore(root, maxFileBytes: 3, quotaBytes: 4);
            var ex = Assert.Throws<LanStoreException>(() => small.InitUpload("big.bin", 4));
            Assert.Equal(413, ex.StatusCode);
            var ok = small.InitUpload("a.bin", 3);
            await small.AppendChunkAsync(ok.Id, 0, new MemoryStream(new byte[3]));
            await small.CompleteUploadAsync(ok.Id);

            var quota = Assert.Throws<LanStoreException>(() => small.InitUpload("b.bin", 2));
            Assert.Equal(507, quota.StatusCode);
            Assert.Equal(3, small.InboxBytes());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ShareStore_CreatesResolvesPersistsAndExpires()
    {
        var root = TempDir();
        try
        {
            var file = Path.Combine(root, "report.pdf");
            File.WriteAllText(file, "hello");
            var dir = Path.Combine(root, "folder");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "a.txt"), "a");
            File.WriteAllText(Path.Combine(dir, "b.txt"), "bb");

            var store = new LanShareStore(root);
            var created = store.Create([file, dir]);
            Assert.Equal(2, created.Count);
            Assert.All(created, c => Assert.Matches("^[0-9a-f]{24}$", c.Token));
            var fileShare = created[0];
            Assert.False(fileShare.IsDirectory);
            Assert.Equal(5, fileShare.Size);
            var dirShare = created[1];
            Assert.True(dirShare.IsDirectory);
            Assert.Equal(3, dirShare.Size);
            Assert.NotNull(store.Resolve(fileShare.Token));
            Assert.Null(store.Resolve("not-a-token"));

            var reloaded = new LanShareStore(root);
            Assert.Equal(2, reloaded.List().Count);
            Assert.True(reloaded.Revoke(fileShare.Token));
            Assert.Null(reloaded.Resolve(fileShare.Token));

            var shortLived = new LanShareStore(root, TimeSpan.FromMilliseconds(1));
            var quick = shortLived.Create([file]);
            Thread.Sleep(10);
            Assert.Null(shortLived.Resolve(quick[0].Token));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Server_Endpoints_WorkOverLoopback()
    {
        var root = TempDir();
        await using var server = new LanServer("123456", 0, root, loopbackOnly: true);
        var port = await server.StartAsync();
        Assert.True(port > 0);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        var index = await http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
        var html = await index.Content.ReadAsStringAsync();
        Assert.Contains("局域网连接", html);
        Assert.Contains("zh-CN-XiaoxiaoNeural", html);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/app.js")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/app.css")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/manifest.webmanifest")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/health")).StatusCode);

        // 鉴权
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/queue")).StatusCode);
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/queue"))
        {
            req.Headers.Add("X-Pin", "123456");
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(req)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/queue?pin=123456")).StatusCode);

        // 发送通知
        var send = await http.PostAsJsonAsync("/api/send", new
        {
            title = "测试通知",
            content = "局域网集成测试 " + Guid.NewGuid().ToString("N")[..6],
            type = "corner",
            duration = 2,
            speak = false,
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(HttpStatusCode.Unauthorized, send.StatusCode);
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/send"))
        {
            req.Headers.Add("X-Pin", "123456");
            req.Content = JsonContent.Create(new { title = "测试通知", content = "集成测试 " + Guid.NewGuid().ToString("N")[..6], speak = false });
            var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
            Assert.True(json.GetProperty("ok").GetBoolean());
            Assert.False(string.IsNullOrEmpty(json.GetProperty("id").GetString()));
        }

        // 分块上传
        var content = Encoding.UTF8.GetBytes("hello-lan");
        var initResp = await PostJsonAsync(http, "/api/uploads/init", new { name = "from-phone/测试.txt", size = content.Length });
        var init = JsonDocument.Parse(await initResp.Content.ReadAsStringAsync()).RootElement;
        var uploadId = init.GetProperty("id").GetString()!;
        Assert.Equal("from-phone/测试.txt", init.GetProperty("name").GetString());

        using (var put = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{uploadId}/chunk?offset=0"))
        {
            put.Headers.Add("X-Pin", "123456");
            put.Content = new ByteArrayContent(content);
            var putResp = await http.SendAsync(put);
            Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
            var putJson = JsonDocument.Parse(await putResp.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(content.Length, putJson.GetProperty("received").GetInt32());
        }
        var complete = await PostJsonAsync(http, $"/api/uploads/{uploadId}/complete", new { });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        var done = JsonDocument.Parse(await complete.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("from-phone/测试.txt", done.GetProperty("name").GetString());

        // 列表与下载
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/files"))
        {
            req.Headers.Add("X-Pin", "123456");
            var filesResp = await http.SendAsync(req);
            var filesJson = JsonDocument.Parse(await filesResp.Content.ReadAsStringAsync()).RootElement;
            Assert.Contains(filesJson.GetProperty("files").EnumerateArray(), f => f.GetProperty("name").GetString() == "from-phone/测试.txt");
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/files/download?name=from-phone%2F%E6%B5%8B%E8%AF%95.txt")).StatusCode);
        var downloaded = await http.GetByteArrayAsync("/api/files/download?name=from-phone%2F%E6%B5%8B%E8%AF%95.txt&pin=123456");
        Assert.Equal("hello-lan", Encoding.UTF8.GetString(downloaded));

        // 分享
        var inboxFile = server.Files.ResolveInboxPath("from-phone/测试.txt")!;
        var shareDir = Path.Combine(root, "share-folder");
        Directory.CreateDirectory(shareDir);
        await File.WriteAllTextAsync(Path.Combine(shareDir, "a.txt"), "alpha");
        var shares = server.Shares.Create([inboxFile, shareDir]);
        var fileShare = await http.GetByteArrayAsync($"/s/{shares[0].Token}");
        Assert.Equal("hello-lan", Encoding.UTF8.GetString(fileShare));
        var zipBytes = await http.GetByteArrayAsync($"/s/{shares[1].Token}");
        using (var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
        {
            Assert.Contains(zip.Entries, e => e.FullName == "share-folder/a.txt");
        }
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/s/000000000000000000000000")).StatusCode);

        // 文本与设备
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/clipboard")).StatusCode);
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/clipboard"))
        {
            req.Headers.Add("X-Pin", "123456");
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(req)).StatusCode);
        }
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/clipboard"))
        {
            req.Headers.Add("X-Pin", "123456");
            req.Content = JsonContent.Create(new { text = "  " });
            Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(req)).StatusCode);
        }
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/device"))
        {
            req.Headers.Add("X-Pin", "123456");
            var dev = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, dev.StatusCode);
        }
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/device/action"))
        {
            req.Headers.Add("X-Pin", "123456");
            req.Content = JsonContent.Create(new { action = "shutdown" });
            Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(req)).StatusCode);
        }
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/device/action"))
        {
            req.Headers.Add("X-Pin", "123456");
            req.Content = JsonContent.Create(new { action = "nope" });
            Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(req)).StatusCode);
        }
    }

    private static async Task<HttpResponseMessage> PostJsonAsync(HttpClient http, string url, object payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("X-Pin", "123456");
        req.Content = JsonContent.Create(payload);
        return await http.SendAsync(req);
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glimpseon-lan-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
