using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RealityDismo.Csfd;

namespace Reports;

public static class SkTorrent
{
    static readonly Regex DetailLinks = new("\\bhref\\s*=\\s*[\"'](?<url>[^\"']*details\\.php\\?[^\"']+)[\"']", RegexOptions.IgnoreCase);
    static readonly Regex Id = new(@"(?:\?|&)id=(?<id>[a-f0-9]{40})(?:&|$)", RegexOptions.IgnoreCase);
    public static string[] ParseListing(string html, Uri listing)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in DetailLinks.Matches(html))
        {
            var href = WebUtility.HtmlDecode(match.Groups["url"].Value);
            if (!Uri.TryCreate(listing,href,out var uri) || uri.Host != listing.Host || uri.AbsolutePath != "/torrent/details.php") continue;
            var id = Id.Match(uri.Query);
            if (id.Success) urls.Add($"https://sktorrent.eu/torrent/details.php?id={id.Groups["id"].Value.ToLowerInvariant()}");
        }
        if (urls.Count == 0 && !WebUtility.HtmlDecode(html).Contains("Nenasli ste co ste hladali",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Listing has neither detail links nor the explicit empty-result marker");
        return urls.Order(StringComparer.Ordinal).ToArray();
    }
    public static FetchResult ValidateDetail(string url, FetchResult result)
    {
        if (result.Error is not null) return result;
        var id = Id.Match(new Uri(url).Query);
        var html = WebUtility.HtmlDecode(Encoding.UTF8.GetString(result.Body ?? []));
        // A login form is also present on valid anonymous details, so require a download
        // link for this exact infohash rather than rejecting every page containing a login form.
        var valid = id.Success && Regex.IsMatch(html,
            "\\bhref\\s*=\\s*[\"'][^\"']*download\\.php\\?[^\"']*\\bid=" + Regex.Escape(id.Groups["id"].Value) + "(?:&|[\"'])",RegexOptions.IgnoreCase);
        return valid ? result : result with { Error="invalid-detail: expected torrent download link missing" };
    }
    public static async Task Discover(string directory, Uri listing, HttpClient client, CancellationToken cancellation = default)
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        var previousPages = new HashSet<string>(StringComparer.Ordinal);
        for (var page=0; ; page++)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            var uri = new Uri(listing.AbsoluteUri + (listing.Query.Length > 0 ? "&" : "?") + "page=" + page);
            using var response = await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
            response.EnsureSuccessStatusCode();
            var html = await response.Content.ReadAsStringAsync(deadline.Token);
            var urls = ParseListing(html,listing);
            Console.WriteLine($"Listing page={page}; items={urls.Length}; unique_before={all.Count}");
            if (urls.Length == 0) break;
            if (!previousPages.Add(string.Join('\n',urls)))
                throw new InvalidDataException("Listing repeated an entire page; refusing an incomplete sitemap");
            all.UnionWith(urls);
        }
        if (all.Count == 0) throw new InvalidDataException("Refusing to replace sitemap with an empty catalogue");
        var root = Path.GetFullPath(directory);
        var temporary = Path.Combine(root,"sitemap-download-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            XNamespace ns="http://www.sitemaps.org/schemas/sitemap/0.9";
            var chunk=0;
            foreach(var urls in all.Order(StringComparer.Ordinal).Chunk(50000))
            {
                var document=new XDocument(new XElement(ns+"urlset",urls.Select(url=>new XElement(ns+"url",new XElement(ns+"loc",url)))));
                await using var output=File.Create(Path.Combine(temporary,$"sitemap-{++chunk:D4}.xml"));
                await document.SaveAsync(output,SaveOptions.None,cancellation);
            }
            var destination=Path.Combine(root,"sitemap");
            if(Directory.Exists(destination)) Directory.Delete(destination,true);
            Directory.Move(temporary,destination);
            Console.WriteLine($"Sitemap complete: urls={all.Count}; files={chunk}");
        }
        finally { if(Directory.Exists(temporary)) Directory.Delete(temporary,true); }
    }
    public static async Task MainDiscover(string directory)
    {
        using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"config.json")));
        var listing=new Uri(config.RootElement.GetProperty("listingUrl").GetString()!);
        using var client=new HttpClient(new HttpClientHandler { AutomaticDecompression=DecompressionMethods.All }) { Timeout=Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        await Discover(directory,listing,client);
    }
}
