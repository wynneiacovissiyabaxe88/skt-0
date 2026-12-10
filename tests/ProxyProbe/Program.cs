using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Reports;
using RealityDismo.Csfd;

var proxyUrl = Environment.GetEnvironmentVariable("PROXY_URL") ?? throw new Exception("PROXY_URL missing");
var urls = new[] {
    "https://sktorrent.eu/torrent/details.php?id=034d9bc60bae56cd4095cfd5f597a9effac531ba",
    "https://sktorrent.eu/torrent/details.php?id=80f3fe1d8897808488a39e4257ec39ad43da5404"
};
var lines = new List<string> { "## Proxy comparison", "", "| Route | URL | HTTP | Bytes | Seconds | Result |", "|---|---|---:|---:|---:|---|" };
foreach (var useProxy in new[] { false, true })
{
    var route = useProxy ? "proxy" : "direct";
    HttpMessageHandler Handler() => new HttpClientHandler {
        Proxy = useProxy ? new WebProxy(proxyUrl) : null, UseProxy = useProxy,
        AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false,
        UseCookies = true, CookieContainer = new CookieContainer()
    };
    using (var identity = new HttpClient(Handler()) { Timeout = TimeSpan.FromSeconds(60) })
    {
        try { Console.WriteLine($"{route} identity: {await identity.GetStringAsync("https://check.torproject.org/api/ip")}"); }
        catch (Exception e) { Console.WriteLine($"{route} identity failed: {e.Message}"); }
    }
    using var fetcher = new CrawlFetcher(Handler);
    foreach (var url in urls)
    {
        var watch = Stopwatch.StartNew();
        var result = SkTorrent.ValidateDetail(url, await fetcher.Fetch(url, CancellationToken.None));
        Console.WriteLine(JsonSerializer.Serialize(new { route, url, result.Status, bytes=result.Body?.Length ?? 0, seconds=watch.Elapsed.TotalSeconds, result.Error }));
        lines.Add($"| {route} | {url} | {result.Status} | {result.Body?.Length ?? 0} | {watch.Elapsed.TotalSeconds:F2} | {(result.Error ?? "success").Replace("|", "/").Replace("\n", " ")} |");
    }
}
var summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
if (!string.IsNullOrEmpty(summary)) await File.AppendAllLinesAsync(summary, lines);
