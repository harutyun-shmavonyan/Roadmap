using Roadmap.Api.Research;
using System.Text.Json;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;

var exposure=Exposure.Calculate(new() { ["F1"]=20, ["F2"]=30, ["A"]=50 },
    new() { ["F1"]=new(){ ["A"]=10, ["B"]=80 }, ["F2"]=new(){ ["A"]=40, ["B"]=60 } });
if(exposure.Length!=2 || exposure[0]!=new Exposure("A",50,14,64,2) ||
    exposure[1]!=new Exposure("B",0,34,34,2)) throw new Exception("Overlap calculation failed");

var sample="iShares Semiconductor ETF\nFund Holdings as of,"+Desk.Day.ToString("yyyy-MM-dd")+"\nTicker,Name,Asset Class,Weight (%)\n"+
    string.Join("\n",Enumerable.Range(1,10).Select(i=>$"X{i},\"US, Inc\",Equity,9.9"))+"\nUSD,Dollar,Cash,1\n";
if(FundData.Parse("SOXX",Encoding.UTF8.GetBytes(sample)).Weights.Values.Sum()!=99) throw new Exception("CSV weights");
foreach(var bad in new[]{sample.Replace("9.9","0.1"),sample.Replace("9.9","20"),sample.Replace(Desk.Day.ToString("yyyy-MM-dd"),"2001-02-01")})
{
    try { FundData.Parse("SOXX",Encoding.UTF8.GetBytes(bad)); throw new Exception("Accepted corrupt download"); }
    catch(InvalidDataException) {}
}
Console.WriteLine("Exposure, residual, CSV and validation checks passed.");

if(args.Contains("--postgres"))
{
    // Opt in only with a disposable, empty test database. Run the real migration and worker.
    string connection=Environment.GetEnvironmentVariable("FEEDS_TEST_DATABASE") ?? throw new Exception("Missing test database");
    using var services=new ServiceCollection().AddDbContext<RoadmapDbContext>(o=>o.UseNpgsql(connection)).BuildServiceProvider();
    using var scope=services.CreateScope();
    var db=scope.ServiceProvider.GetRequiredService<RoadmapDbContext>();
    if((await db.Database.GetAppliedMigrationsAsync()).Any()) throw new Exception("Requires an empty database");
    await db.Database.MigrateAsync();
    var settings=MarketDataSettings.FromEnvironment();
    using var worker=new PublicFeeds(services.GetRequiredService<IServiceScopeFactory>(),settings,NullLogger<PublicFeeds>.Instance);
    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
    await worker.StartAsync(timeout.Token);
    while((await PublicFeeds.Read(db)).Count<8) await Task.Delay(500,timeout.Token);
    await worker.StopAsync(default);
    foreach(var row in (await PublicFeeds.Read(db)).Values) Console.WriteLine($"{row.Feed} {row.Failure ?? "saved"}");
    using var tx=await db.Database.BeginTransactionAsync();
    await db.Database.ExecuteSqlRawAsync("UPDATE research_feeds SET failure='HTTP 403' WHERE feed='sec'");
    var stale=await CompanyScreen.Run(db,settings,"",12,default);
    if(!stale.Contains("\"cachedAfterFailure\":true")) throw new Exception("Missing cache flag");
    await db.Database.ExecuteSqlRawAsync("UPDATE research_feeds SET fetched=now()-interval '8 days' WHERE feed='sec'");
    var result=await CompanyScreen.Run(db,settings,"",12,default);
    if(!result.Contains("highestNetMargins") || !result.Contains("HTTP 403")) throw new Exception("Missing annual fallback");
    await tx.RollbackAsync();
    Console.WriteLine("Passed PostgreSQL migration, worker, cache and fallback checks.");
}

if(args.Contains("--live"))
{
    using var http=new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, AutomaticDecompression=DecompressionMethods.All });
    http.DefaultRequestHeaders.UserAgent.ParseAdd("roadmap-portfolio/1.0 (+https://github.com/harutyun-shmavonyan/Roadmap; personal portfolio tracker)");
    var failures=0;
    foreach(var (key,url) in FundData.Urls.Append(new("annual",CompanyScreen.AnnualUrl)).Append(new("sec","")))
    {
        try
        {
            if(key=="sec") {
                using var doc=JsonDocument.Parse(await CompanyScreen.Quarterly(http,default));
                Console.WriteLine($"Quarterly eligible {doc.RootElement.GetProperty("eligible")}");
                continue;
            }
            var raw=await PublicFeeds.Download(http,url,default);
            if(key=="annual") {
                using var doc=JsonDocument.Parse(CompanyScreen.Annual(raw));
                Console.WriteLine($"Annual eligible {doc.RootElement.GetProperty("rows").GetArrayLength()}");
                continue;
            }
            var f=FundData.Parse(key,raw);
            Console.WriteLine($"{key} {f.AsOf:yyyy-MM-dd} {f.Weights.Count} {f.Weights.Values.Sum()}%");
        }
        catch(Exception e) { Console.WriteLine($"{key}: {e.Message} {e.StackTrace?.Split('\n').FirstOrDefault(x=>x.Contains("FundData.cs"))}"); failures++; }
    }
    if(failures!=0) Environment.ExitCode=1;
}
