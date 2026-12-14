using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.FileProviders;
using Xunit;
using static PerfKit.Web.Tests.ApiTestHelpers;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class StaticAssetsTests
{
    /// <summary>The one external-looking string allowed: the SVG namespace URI, which is an identifier, not a fetch.</summary>
    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    private static readonly string[] Modules =
        ["main.js", "api.js", "store.js", "ui.js", "table.js", "chart.js", "folderPicker.js", "pages/placeholder.js"];

    [Fact]
    public async Task AllModulesAreServedWithJsMime()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            foreach (var m in Modules)
            {
                var r = await GetAsync(client, "/app/" + m);
                Assert.True(r.StatusCode == System.Net.HttpStatusCode.OK, m + " → " + (int)r.StatusCode);
                var type = r.Content.Headers.ContentType?.MediaType;
                Assert.True(type is "text/javascript" or "application/javascript", m + " → " + type);
            }
            foreach (var css in new[] { "theme.css", "app.css" })
            {
                var r = await GetAsync(client, "/app/" + css);
                Assert.Equal(System.Net.HttpStatusCode.OK, r.StatusCode);
                Assert.Equal("text/css", r.Content.Headers.ContentType?.MediaType);
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task IndexLoadsMainModuleAndNoExternalUrls()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await GetAsync(client, "/");
            Assert.Equal(System.Net.HttpStatusCode.OK, r.StatusCode);
            var html = await r.Content.ReadAsStringAsync();
            Assert.Contains("<script type=\"module\" src=\"/app/main.js\"></script>", html);
            Assert.DoesNotContain("http://", html);
            Assert.DoesNotContain("https://", html);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void NoStaticFileReferencesExternalHosts()
    {
        var files = new ManifestEmbeddedFileProvider(typeof(PerfKitServer).Assembly, "wwwroot");
        var all = Enumerate(files, "").ToList();
        Assert.Contains(all, f => f.Path == "/app/main.js");
        Assert.Contains(all, f => f.Path == "/index.html");
        foreach (var (path, info) in all)
        {
            using var s = info.CreateReadStream();
            using var reader = new StreamReader(s);
            var text = reader.ReadToEnd().Replace(SvgNamespace, "");
            Assert.False(text.Contains("http://"), path + " contains http://");
            Assert.False(text.Contains("https://"), path + " contains https://");
        }
    }

    private static IEnumerable<(string Path, IFileInfo Info)> Enumerate(IFileProvider p, string dir)
    {
        foreach (var f in p.GetDirectoryContents(dir.Length == 0 ? "/" : dir))
        {
            var path = dir + "/" + f.Name;
            if (f.IsDirectory)
                foreach (var x in Enumerate(p, path)) yield return x;
            else
                yield return (path, f);
        }
    }
}
