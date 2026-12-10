using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Reports;

public static class Sitemaps
{
    public static async Task Download(string directory, Uri index, HttpClient client, CancellationToken cancellation = default)
    {
        var root = Path.GetFullPath(directory);
        var temporary = Path.Combine(root,"sitemap-download-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var queue = new Queue<Uri>(); queue.Enqueue(index);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (queue.TryDequeue(out var uri))
            {
                cancellation.ThrowIfCancellationRequested();
                if (!seen.Add(uri.AbsoluteUri)) continue;
                if (uri.Scheme is not ("http" or "https")) throw new InvalidDataException("Invalid sitemap URL scheme");
                var name = uri == index ? "index.xml" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri))).ToLowerInvariant()+".xml";
                var path = Path.Combine(temporary,name);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                deadline.CancelAfter(TimeSpan.FromSeconds(60));
                using var response = await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
                response.EnsureSuccessStatusCode();
                await using (var output = File.Create(path))
                    await response.Content.CopyToAsync(output,deadline.Token);
                // Reject error pages or broken XML before replacing the stored sitemap.
                using var reader = XmlReader.Create(path,new XmlReaderSettings { Async=true,DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null });
                var document = await XDocument.LoadAsync(reader,LoadOptions.None,deadline.Token);
                var kind = document.Root?.Name.LocalName;
                if (kind == "sitemapindex")
                {
                    foreach (var entry in document.Root!.Elements().Where(e=>e.Name.LocalName=="sitemap"))
                    {
                        var loc = entry.Elements().Single(e=>e.Name.LocalName=="loc").Value.Trim();
                        queue.Enqueue(new Uri(uri,loc));
                    }
                }
                else if (kind != "urlset") throw new InvalidDataException($"Unexpected sitemap document at {uri}");
                Console.WriteLine($"Sitemap downloaded: {uri}; bytes={new FileInfo(path).Length}");
            }
            var destination = Path.Combine(root,"sitemap");
            if (Directory.Exists(destination)) Directory.Delete(destination,true);
            Directory.Move(temporary,destination);
            Console.WriteLine($"Sitemap snapshot complete: {seen.Count} XML files");
        }
        finally
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary,true);
        }
    }
    public static async Task MainDownload(string directory)
    {
        using var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"config.json")));
        var uri = new Uri(config.RootElement.GetProperty("sitemapUrl").GetString()!);
        using var client = new HttpClient(new HttpClientHandler { AutomaticDecompression=DecompressionMethods.All }) { Timeout=Timeout.InfiniteTimeSpan };
        await Download(directory,uri,client);
    }
}
