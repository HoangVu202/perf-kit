using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

internal static class ApiTestHelpers
{
    public const string Cookie = "perfkit_7720=" + Token;

    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? json = null)
    {
        var req = Req(HttpMethod.Post, path, cookie: Cookie);
        req.Headers.Add("X-PerfKit", "1");
        if (json != null) req.Content = new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        return await client.SendAsync(req);
    }

    public static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path) =>
        await client.SendAsync(Req(HttpMethod.Get, path, cookie: Cookie));

    public static async Task<JsonElement> StateAsync(HttpClient client)
    {
        var r = await GetAsync(client, "/api/state");
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    /// <summary>Commands are queued on the loop; this returns after everything posted so far has run.</summary>
    public static Task Barrier(Microsoft.AspNetCore.Builder.WebApplication app) =>
        ((UiLoop)app.Services.GetService(typeof(UiLoop))!).InvokeAsync(() => 0);

    public static async Task<JsonElement> WaitStateAsync(HttpClient client, Func<JsonElement, bool> ok, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        JsonElement s;
        do
        {
            s = await StateAsync(client);
            if (ok(s)) return s;
            await Task.Delay(50);
        } while (DateTime.UtcNow < until);
        throw new TimeoutException("state condition not reached: " + s.GetRawText());
    }

    public static string MakeSession(string root, string name)
    {
        var d = Path.Combine(root, "g", name);
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "meta.json"),
            "{\"gameId\":\"g\",\"version\":\"1\",\"startTimeUtc\":\"2026-10-15T10:15:00Z\"}");
        return d;
    }
}
