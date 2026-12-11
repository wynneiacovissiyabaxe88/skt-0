using System.Net;
using System.Text;
using System.Text.Json;
using Reports;
using RealityDismo.Csfd;

var root=Path.Combine(Path.GetTempPath(),"report-tests-"+Guid.NewGuid());
Directory.CreateDirectory(root);
try
{
    void Check(bool value,string name) { if(!value) throw new Exception(name); Console.WriteLine("PASS "+name); }
    var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    try
    {
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var incoming = Task.Run(async () => {
            using var connection = await listener.AcceptTcpClientAsync();
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, leaveOpen:true);
            var first = await reader.ReadLineAsync();
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"));
            return first;
        });
        using var proxyHandler = CrawlTransport.CreateHandler(new CrawlStatisticsFeature(), $"http://127.0.0.1:{port}");
        using var client = new HttpClient(proxyHandler) { Timeout = TimeSpan.FromSeconds(5) };
        Check(await client.GetStringAsync("http://proxy-test.invalid/example") == "ok", "configured proxy transports HTTP without resolving origin locally");
        Check((await incoming.WaitAsync(TimeSpan.FromSeconds(5))) == "GET http://proxy-test.invalid/example HTTP/1.1", "proxy receives the original absolute request URL");
    }
    finally { listener.Stop(); }
    var url="https://www.csfd.cz/film/1/";
    Check(Report.Partition(url,1000)==848,"SHA256 big-endian partition compatibility");
    File.WriteAllText(Path.Combine(root,"index.xml"),"<sitemapindex><sitemap><loc>https://host/map.xml</loc></sitemap></sitemapindex>");
    File.WriteAllText(Path.Combine(root,"map.xml"),$"<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\"><url><loc>{url}</loc></url><url><loc>{url}</loc></url><url><loc>https://host/another</loc></url></urlset>");
    var urls=Enumerable.Range(0,2000).SelectMany(n=>Report.SelectUrls(root,n,2000)).ToArray();
    Check(urls.Length==2 && urls.Distinct().Count()==2,"every URL belongs to exactly one partition, index excluded, duplicates removed");
    var metadata=new PageMetadata("https://host/--><script>",DateTimeOffset.UtcNow,500,"text/html",false,"a-->b",3,1);
    var comment=Report.Comment(metadata);
    Check(comment.IndexOf("-->",StringComparison.Ordinal)==comment.Length-4,"safe HTML comment boundary");
    var parsed=JsonSerializer.Deserialize<PageMetadata>(comment[22..^5],Report.JsonOptions);
    Check(parsed!.Url==metadata.Url,"metadata JSON roundtrip");

    var snapshot=Path.Combine(root,"snapshot"); Directory.CreateDirectory(snapshot);
    var sitemapHandler=new SitemapHandler(); using var sitemapClient=new HttpClient(sitemapHandler);
    await Sitemaps.Download(snapshot,new Uri("https://example.test/index.xml"),sitemapClient);
    Check(Directory.GetFiles(Path.Combine(snapshot,"sitemap"),"*.xml").Length==2,"manual download follows sitemap index and downloads full snapshot");
    var originalIndex=File.ReadAllText(Path.Combine(snapshot,"sitemap","index.xml"));
    sitemapHandler.Fail=true;
    try { await Sitemaps.Download(snapshot,new Uri("https://example.test/index.xml"),sitemapClient); throw new Exception("Expected sitemap failure"); }
    catch (HttpRequestException) { }
    Check(File.ReadAllText(Path.Combine(snapshot,"sitemap","index.xml"))==originalIndex,"failed sitemap download preserves previous complete snapshot");
    Check(Directory.GetDirectories(snapshot).Length==1,"failed download removes temporary incomplete snapshot");
    var a = new string('a',40); var b = new string('b',40);
    var listing = new Uri("https://sktorrent.eu/torrent/torrents_v2.php?active=0");
    var listed = $"<a href=\"details.php?name=whatever&amp;id={a}\">A</a><a href=\"details.php?id={a}\">A duplicate</a>";
    Check(SkTorrent.ParseListing(listed,listing).SequenceEqual(new[] { $"https://sktorrent.eu/torrent/details.php?id={a}" }),"canonical infohash links deduplicated");
    try { SkTorrent.ParseListing("<html>Login</html>",listing); throw new Exception("Expected invalid listing"); }
    catch(InvalidDataException) { }
    var discovery = Path.Combine(root,"discovery"); Directory.CreateDirectory(discovery);
    using var listingClient = new HttpClient(new ListingHandler(a,b));
    await SkTorrent.Discover(discovery,listing,listingClient);
    Check(Enumerable.Range(0,200).SelectMany(n=>Report.SelectUrls(Path.Combine(discovery,"sitemap"),n,200)).Distinct().Count()==2,"sequential listing ignores paginator, deduplicates overlaps and covers 200 partitions");
    var before=File.ReadAllText(Path.Combine(discovery,"sitemap","sitemap-0001.xml"));
    using var badClient = new HttpClient(new ListingHandler(a,b,fail:true));
    try { await SkTorrent.Discover(discovery,listing,badClient); throw new Exception("Expected failed listing"); }
    catch(HttpRequestException) { }
    Check(File.ReadAllText(Path.Combine(discovery,"sitemap","sitemap-0001.xml"))==before,"failed listing preserves prior sitemap");
    using var repeatedClient = new HttpClient(new ListingHandler(a,b,repeat:true));
    try { await SkTorrent.Discover(discovery,listing,repeatedClient); throw new Exception("Expected repeated-page failure"); }
    catch(InvalidDataException) { }
    Check(File.ReadAllText(Path.Combine(discovery,"sitemap","sitemap-0001.xml"))==before,"repeating pages cannot publish truncated catalogue");
    var detailUrl=$"https://sktorrent.eu/torrent/details.php?id={a}";
    var goodDetail=new FetchResult(Encoding.UTF8.GetBytes($"<form action='login.php'></form><a href='download.php?id={a}&amp;f=x'>download</a>"),200,"text/html",null);
    Check(SkTorrent.ValidateDetail(detailUrl,goodDetail).Error is null,"anonymous detail with login form accepted");
    Check(SkTorrent.ValidateDetail(detailUrl,goodDetail with { Body=Encoding.UTF8.GetBytes("<html>Login</html>") }).Error is not null,"HTTP 200 login-only page rejected");
    Check(SkTorrent.ValidateDetail(detailUrl.Replace(a,b),goodDetail).Error is not null,"wrong-infohash detail rejected");
    if(Environment.GetEnvironmentVariable("SKT_FIXTURES") is { } fixtures)
    {
        var liveListing=File.ReadAllText(Path.Combine(fixtures,"listing.html"));
        Check(SkTorrent.ParseListing(liveListing,listing).Length==24,"saved anonymous real listing yields 24 entries");
        var saved=new FetchResult(File.ReadAllBytes(Path.Combine(fixtures,"detail.html")),200,"text/html",null);
        Check(SkTorrent.ValidateDetail("https://sktorrent.eu/torrent/details.php?id=80f3fe1d8897808488a39e4257ec39ad43da5404",saved).Error is null,"saved real detail validates");
    }
    var handler=new Handler(); using var fetch=new CrawlFetcher(()=>handler,TimeSpan.FromMilliseconds(20));
    var result=await fetch.Fetch("https://example.test/ok"); Check(result.Error is null,"HTTP 200 success");
    var failed=await fetch.Fetch("https://example.test/error"); Check(failed.Status==503 && failed.Error!=null,"HTTP failure classified");
    await Report.Save(root,"https://example.test/error",failed,1);
    Check(File.ReadAllText(Path.Combine(root,Report.Filename("https://example.test/error"))).EndsWith("failure body"),"failed response body preserved");
    result=await fetch.Fetch("https://example.test/empty"); Check(result.Error!=null,"empty 2xx is failure");
    result=await fetch.Fetch("https://example.test/timeout"); Check(result.Error=="timeout","timeout is page failure");
    result=await fetch.Fetch("https://example.test/network"); Check(result.Error!.StartsWith("network:"),"network error is page failure");
    result=await fetch.Fetch("https://example.test/ok"); Check(result.Error is null,"next request succeeds after failures");
    Check(handler.Maximum==1,"requests sequential");
    var summary = new ReportSummary(6,3);
    summary.Add("https://example.test/ok",result);
    summary.Add("https://example.test/error",failed);
    summary.Add("https://example.test/error2",failed);
    var report = summary.Render(DateTimeOffset.UnixEpoch,DateTimeOffset.UnixEpoch.AddMinutes(2),123,45);
    Check(report.Contains("| Successful | 1 |") && report.Contains("| Failed | 2 |"),"summary uses existing success classification");
    Check(report.Contains("failure body") && report.Contains("pages/"+Report.Filename("https://example.test/error")),"summary links most frequent failed response");
    Check(report.Contains("| Download bytes | 123 |") && report.Contains("| Upload bytes | 45 |"),"summary transport counters");
    Check(report.Contains("HTTP 503"),"summary groups by HTTP status");
    var run = Path.Combine(root,"run"); Directory.CreateDirectory(Path.Combine(run,"sitemap"));
    File.WriteAllText(Path.Combine(run,"config.json"),"{\"repositories\":20,\"branches\":100}");
    var assigned = Enumerable.Range(0,50000).Select(n=>$"https://example.test/{n}")
        .Where(u=>Report.Partition(u,2000)==0).Take(4).ToArray();
    Check(assigned.Length==4,"multiple fixture URLs share partition zero");
    void Sitemap(params string[] values) => File.WriteAllText(Path.Combine(run,"sitemap","map.xml"),
        "<urlset>"+string.Join("",values.Select(u=>$"<url><loc>{u}</loc></url>"))+"</urlset>");
    Sitemap(assigned);
    var attempts = new List<string>();
    Task<FetchResult> Fail(string u,CancellationToken _) { attempts.Add(u); return Task.FromResult(failed); }
    Task<FetchResult> Ok(string u,CancellationToken _) { attempts.Add(u); return Task.FromResult(result); }
    var first = await Report.Run(run,1,1,"main-a",Fail,new());
    Check(first.Failed==4 && attempts.Count==4,"100 percent failure still finishes every URL exactly once");
    Check(File.Exists(Path.Combine(run,"README.md")),"all-failed run still writes README");
    attempts.Clear();
    var second = await Report.Run(run,1,1,"main-a",Ok,new());
    Check(second.Successful==4 && attempts.Count==4,"next pass retries previously failed metadata");
    var oldReadme = File.ReadAllText(Path.Combine(run,"README.md"));
    attempts.Clear();
    var third = await Report.Run(run,1,1,"main-a",Ok,new());
    Check(third.Skipped==4 && attempts.Count==0,"successful pages are never requested again");
    Check(File.ReadAllText(Path.Combine(run,"README.md"))!=oldReadme,"no-work pass changes README");
    var page = Path.Combine(run,"pages",Report.Filename(assigned[0]));
    var body = File.ReadAllBytes(page).SkipWhile(b=>b!=(byte)'\n').Skip(1).ToArray();
    Sitemap(assigned.Skip(1).ToArray());
    var fourth = await Report.Run(run,1,1,"main-b",Ok,new());
    Check(fourth.Removed==1 && Report.ReadMetadata(page)!.RemovedFromSitemapAt!=null,"removed URL remains with removal metadata");
    Check(File.ReadAllBytes(page).SkipWhile(b=>b!=(byte)'\n').Skip(1).SequenceEqual(body),"changing metadata preserves exact response bytes");
    Sitemap(assigned);
    await Report.Run(run,1,1,"main-c",Ok,new());
    Check(Report.ReadMetadata(page)!.RemovedFromSitemapAt==null && attempts.Count==0,"reappearing URL clears removal marker without refetching success");
    var stale = Report.ReadMetadata(page)! with { AttemptedAt = DateTimeOffset.UtcNow.AddDays(-8) };
    await Report.UpdateMetadata(page,stale);
    attempts.Clear();
    await Report.Run(run,1,1,"refresh-failure",Fail,new());
    Check(attempts.Count==1,"only response older than seven days is refreshed");
    Check(Report.ReadMetadata(page)!.Success && Report.ReadMetadata(page)!.AttemptedAt==stale.AttemptedAt,"failed refresh retains last successful response timestamp");
    Check(Report.ReadMetadata(page)!.LastAttemptError!=null,"failed refresh records last attempt separately");
    Check(File.ReadAllBytes(page).SkipWhile(b=>b!=(byte)'\n').Skip(1).SequenceEqual(body),"failed refresh preserves exact successful HTML");
    attempts.Clear();
    await Report.Run(run,1,1,"refresh-success",Ok,new());
    Check(attempts.Count==1 && Report.ReadMetadata(page)!.AttemptedAt>stale.AttemptedAt,"next successful refresh replaces stale response");
    Sitemap();
    var empty = await Report.Run(run,1,1,"main-d",Ok,new());
    Check(empty.Removed==4 && File.ReadAllText(Path.Combine(run,"README.md")).Contains("| Assigned URLs | 0 |"),"empty partition still records a completed run");


}
finally { Directory.Delete(root,true); }

class Handler:HttpMessageHandler
{
    public int Maximum; int active;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        Maximum=Math.Max(Maximum,++active);
        try
        {
            var path=request.RequestUri!.AbsolutePath;
            if(path=="/timeout") await Task.Delay(1000,ct);
            if(path=="/network") throw new HttpRequestException("test reset");
            return new HttpResponseMessage(path=="/error"?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK)
            { RequestMessage=request, Content=new StringContent(path=="/empty"?"":path=="/error"?"failure body":"<html>ok</html>") };
        }
        finally { active--; }
    }
}

class SitemapHandler:HttpMessageHandler
{
    public bool Fail;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var index=request.RequestUri!.AbsolutePath=="/index.xml";
        return Task.FromResult(new HttpResponseMessage(Fail&&!index?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK)
        {
            Content=new StringContent(index?"<sitemapindex><sitemap><loc>https://example.test/map.xml</loc></sitemap></sitemapindex>":"<urlset><url><loc>https://example.test/page</loc></url></urlset>")
        });
    }
}

class ListingHandler(string a,string b,bool fail=false,bool repeat=false):HttpMessageHandler
{
    int next;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if(!request.RequestUri!.Query.EndsWith("page="+next)) throw new Exception("Listing requests not sequential");
        var page=next++;
        var text=page==0||repeat?$"<a href='details.php?id={a}'>A</a>":page==1?$"<a href='details.php?id={a}'>A</a><a href='details.php?id={b}'>B</a>":"Nenasli ste co ste hladali";
        return Task.FromResult(new HttpResponseMessage(fail&&page==1?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK) { Content=new StringContent(text) });
    }
}
