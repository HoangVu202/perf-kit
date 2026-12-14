using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Xunit;
using static PerfKit.Web.Tests.ApiTestHelpers;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class BrowseApiTests
{
    static string Names(JsonElement e, string prop) =>
        string.Join(",", e.GetProperty(prop).EnumerateArray().Select(x => x.GetString()));

    [Fact]
    public async Task ListsSubdirsAndSnapFilesOnly()
    {
        var (app, _, dir) = Create();
        try
        {
            var root = Path.Combine(dir, "browse");
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            File.WriteAllText(Path.Combine(root, "meta.json"), "{}");
            File.WriteAllText(Path.Combine(root, "a.snap"), "x");
            File.WriteAllText(Path.Combine(root, "x.txt"), "x");
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await GetAsync(client, "/api/browse?files=snap&path=" + Uri.EscapeDataString(root));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var j = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("sub", Names(j, "dirs"));
            Assert.Equal("a.snap,meta.json", Names(j, "files"));
            Assert.Equal(Path.GetFullPath(root), j.GetProperty("path").GetString());
            Assert.Equal(dir, j.GetProperty("parent").GetString());

            r = await GetAsync(client, "/api/browse?path=" + Uri.EscapeDataString(root));
            j = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("", Names(j, "files"));
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public async Task FilesAllListsEveryFile()
    {
        var (app, _, dir) = Create();
        try
        {
            var root = Path.Combine(dir, "browse-all");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "adb.exe"), "x");
            File.WriteAllText(Path.Combine(root, "a.snap"), "x");
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await GetAsync(client, "/api/browse?files=all&path=" + Uri.EscapeDataString(root));
            var j = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("a.snap,adb.exe", Names(j, "files"));
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public async Task PickRejectsUnknownKindWithoutOpeningADialog()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await PostAsync(client, "/api/pick", "{\"kind\":\"drive\"}");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public void PickStartFolderFallsBackToTheFilesFolderOrNull()
    {
        var dir = Path.Combine(Path.GetTempPath(), "perfkit-pick-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "adb.exe");
            Assert.Equal(dir, NativePicker.ExistingFolder(dir));
            Assert.Equal(dir, NativePicker.ExistingFolder(file));
            Assert.Null(NativePicker.ExistingFolder(Path.Combine(dir, "missing", "x.exe")));
            Assert.Null(NativePicker.ExistingFolder("  "));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task NonexistentPathIs400()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await GetAsync(client, "/api/browse?path=" + Uri.EscapeDataString(Path.Combine(dir, "nope")));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains("error", await r.Content.ReadAsStringAsync());
            r = await GetAsync(client, "/api/browse?path=relative%2Fdir");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public async Task MissingPathListsHomeAndRoots()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await GetAsync(client, "/api/browse");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var j = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("", j.GetProperty("path").GetString());
            var dirs = j.GetProperty("dirs").EnumerateArray().Select(x => x.GetString()).ToList();
            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), dirs);
            if (OperatingSystem.IsWindows()) Assert.Contains(dirs, d => d!.Length == 3 && d[1] == ':');
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public async Task HostStatsWithoutServiceReturnsEmptyRows()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            foreach (var q in new[] { "", "?serial=abc", "?serial=abc&minutes=999" })
            {
                var r = await GetAsync(client, "/api/hoststats" + q);
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var j = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
                Assert.Equal(0, j.GetProperty("rows").GetArrayLength());
            }
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public async Task NetworkAndPartiallyQualifiedPathsAre400()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var bad = new List<string>
            {
                @"\\host\share", "//host/share", @"\\?\C:\", @"/\host\share", @"\/host\share", @"\??\UNC\host\share",
            };
            if (OperatingSystem.IsWindows()) { bad.Add("C:foo"); bad.Add(@"\foo"); }
            foreach (var p in bad)
            {
                var r = await GetAsync(client, "/api/browse?path=" + Uri.EscapeDataString(p));
                Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
                var body = await r.Content.ReadAsStringAsync();
                // The pre-IO branch answered, not an IO failure from Directory.Exists/GetFullPath.
                Assert.Contains("đường dẫn cục bộ", body, StringComparison.Ordinal);
                Assert.DoesNotContain("Không đọc được", body, StringComparison.Ordinal);
            }
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }
}
