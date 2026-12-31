using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Research;
using Roadmap.Api.Data;
using static Roadmap.Api.Research.OpportunityCollector;

void Assert(bool pass,string reason) { if(!pass) throw new Exception(reason); }
var now=DateTime.UtcNow;
var feed=Sources[0];
var rss=Encoding.UTF8.GetBytes($"""
<rss><channel>
<item><link>https://test.example/item?utm_source=abc</link><title>Dated item</title><pubDate>{now.AddDays(-1):R}</pubDate></item>
<item><link>https://test.example/item#section</link><title>Dated item</title><pubDate>{now.AddDays(-1):R}</pubDate></item>
<item><link>https://test.example/old</link><title>Old item</title><pubDate>{now.AddDays(-99):R}</pubDate></item>
<item><link>https://test.example/future</link><title>Future item</title><pubDate>{now.AddDays(1):R}</pubDate></item>
</channel></rss>
""");
Assert(Headlines(feed,rss,now).Single().Link=="https://test.example/item","news dedup and dates");
var day=Desk.Day;
var members=Enumerable.Range(1,6).Select(i=>new Member("L"+i,"Listing "+i,"Example","Food","US",100m)).ToArray();
var mark=members.Select((x,i)=>x with {Usd=i==0?80:105}).ToArray();
var pair=OpportunityIntake.Rank([new("IVV",day,now,Desk.J(mark)),new("IVV",day.AddDays(-28),now,Desk.J(members))],new()).First();
Assert(pair.Move==-20 && pair.Relative==-25,"within-sector repricing");
if(args.Length==0){Console.WriteLine("Parser and relative-price tests passed. Supply a local test port for database tests.");return;}
var port=int.Parse(args[0]);
var database="opportunity_test_"+Guid.NewGuid().ToString("N");
var connection=$"Host=127.0.0.1;Port={port};Username=agent;Database={database};Pooling=false";
await using var db=new RoadmapDbContext(new DbContextOptionsBuilder<RoadmapDbContext>().UseNpgsql(connection).Options);
try
{
    var migrator=Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
    await migrator.MigrateAsync("20261231173000_OpportunityRuns");
    var book=Guid.NewGuid();
    db.Portfolios.Add(new(){Id=book,Name="Sample"});
    await db.SaveChangesAsync();
    var key=ResearchBook.Capture(await Desk.Book(db,book)).Key;
    Citation first=new("Orders","https://corp.example/orders",day);
    RunCard card=new("LMP","XNAS","Luma","Stock","Watch","USD",85,now,80,90,"Orders improved","Backlog","Check receipts",
        "Cash improves","Flat volumes","Limited history","limited","Credit risk","ETF cheaper","Orders turn",[first],"Based on cash");
    var old=new RunInput(Guid.NewGuid(),null,key,now.AddHours(-2),now.AddHours(-1),"complete","Earlier finding.",null,[],[card],[]);
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO opportunity_runs(book,id,cutoff,status,summary,payload,comparison)
        VALUES({book},{old.Id},{old.Cutoff.UtcDateTime},{old.Status},{old.Summary},{Desk.J(old)}::jsonb,'[]')
        """);
    await db.Database.MigrateAsync();
    Assert((await OpportunityIntake.Memory(db,book)).Single().Key=="XNAS:LMP","legacy carry forward");
    await Ingest(db,feed,rss,default);
    await Ingest(db,feed,rss,default);
    Assert((await OpportunityIntake.Read(db)).Counts.Headlines==1,"idempotent refresh");
    await db.Database.ExecuteSqlRawAsync("INSERT INTO opportunity_feeds(name,checked,success) VALUES('retired',now(),now())");
    Assert((await OpportunityIntake.Read(db)).Counts.Feeds==1,"retired feeds excluded");
    if(args.Length>1)
    {
        foreach(var f in Sources)
        {
            try {await Ingest(db,f,File.ReadAllBytes(Path.Combine(args[1],f.Id)),default);}
            catch(Exception ex)when(ex is InvalidDataException or System.Xml.XmlException){Console.WriteLine($"{f.Id} {ex.Message}");}
        }
        var annual=CompanyScreen.Annual(File.ReadAllBytes(Path.Combine(args[1],"annual")));
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO research_feeds(feed,checked_at,fetched,payload) VALUES('annual',now(),now(),{annual})");
        Console.WriteLine(Desk.J(await OpportunityIntake.Section(db,book,"opportunities")));
        foreach(var mode in new[]{"news","screen","all","desk","case:XNAS:LMP","memory","feeds"})
            Console.WriteLine($"{mode} {Desk.J(await OpportunityIntake.Section(db,book,"opportunities:"+mode)).Length}");
    }
    var second=new Citation("Trade coverage","https://trade.example/news",day);
    var quote=new Citation("Closing marks","https://exchange.example/marks",day);
    var sources=new[]{new ReadSource(first.Title,first.Url,day,"document","Corp","Orders rose"),
        new ReadSource(second.Title,second.Url,day,"article","Trade","Credit tightened"),
        new ReadSource(quote.Title,quote.Url,day,"data","Exchange","Closed at 85")};
    var checks=OpportunityRuns.Plan.Select(k=>new RunCheck(k,k,"Checked evidence",k=="companies"?"lead":"quiet",
        k=="bargains"?second:k=="market"?quote:first,k=="exploration")).ToArray();
    Wave[] waves=[new("discovery","Check supply",checks[..^1].Select(x=>x.Key).ToArray(),"Orders rising"),
        new("challenge","Test credit",["bargains"],"Stress reflected in price")];
    var idea=new ResearchCase("XNAS:LMP","Equipment","card","Above hurdle",["companies","bargains"],day.AddDays(30),
        "Shipments grow 5%","Industry growth");
    var audit=new RunAudit(sources,[idea],waves,"Mock screening","All material leads evaluated",[],"Separate public price sample");
    var buy=card with {Call="Consider buying",Low=81,Model=new(60,90,100,130,10,0.01m),Fit="unassessed",
        FitReason="Missing cash",Sources=[first,second,quote],Exception="Novel process with separate stress test",Review="Independent lower case",
        Evidence=OpportunityRuns.Requirements.ToDictionary(k=>k,k=>"Synthetic check "+k)};
    var run=old with {Id=Guid.NewGuid(),Previous=old.Id,Version=4,Cutoff=now,Cards=[buy],Checks=checks,Audit=audit};
    async Task Reject(RunInput bad,string reason){
        var result=await OpportunityRuns.Save(db,book,bad);
        Assert(result.Error?.Contains(reason,StringComparison.OrdinalIgnoreCase)==true,$"Expected {reason}, got {result.Error}");
    }
    await Reject(run with {Version=3},"version");
    await Reject(run with {Cards=[buy with {Price=95}]},"out-of-range");
    await Reject(run with {Cards=[buy with {High=91}]},"scenario");
    await Reject(run with {Cards=[buy with {HistoryStatus="supported",Episodes=6}]},"episodes");
    await Reject(run with {Cards=[buy with {Sources=[first,second]}]},"current data");
    await Reject(run with {Status="partial",Gap="No quote"},"evidence");
    await Reject(run with {Audit=audit with {Cases=[]}},"lead");
    await Reject(run with {Cards=[]},"widen");
    await Reject(run with {Audit=audit with {Sources=[..sources,sources[0] with {Url=first.Url+"?utm_campaign=x"}]}},"once");
    var saved=await OpportunityRuns.Save(db,book,run);
    Assert(saved.Error==null,saved.Error??"save");
    Assert((await OpportunityRuns.Save(db,book,run)).Error==null,"retry");
    await Reject(run with{Summary="Overwrite."},"different");
    await Reject(run with{Id=Guid.NewGuid()},"moved");
    Assert((await OpportunityIntake.Memory(db,book,"XNAS:LMP")).Count==2,"case history");
    Assert((await OpportunityIntake.Memory(db,Guid.NewGuid())).Count==0,"scope");
    Assert(Desk.J((await OpportunityRuns.Detail(db,book,run.Id))!).Contains("cashScreened"),"coverage snapshot");
    Assert(Desk.J(await OpportunityIntake.Section(db,book,$"opportunities:run:{run.Id}:sources:0")).Contains("Closing marks"),"paged evidence");
    Assert(!Desk.J(await OpportunityIntake.Section(db,Guid.NewGuid(),$"opportunities:run:{run.Id}:sources:0")).Contains("Closing marks"),"paged scope");
    Assert(Desk.J(await OpportunityIntake.Section(db,book,"opportunities:sectors")).Length>0,"sector scan");
    var wide=new RunCheck("exploration","wider","Reviewed new sectors","quiet",second,true);
    var latest=run with {Id=Guid.NewGuid(),Previous=run.Id,Cards=[],Checks=[..checks,wide],
        Audit=audit with {Waves=[..waves,new("widening","Look elsewhere",["wider"],"No credible alternative")],
            Cases=[idea with {Disposition="closed",Outcome="retired",Result="Merger ended independent reporting.",Due=null}]}};
    Assert((await OpportunityRuns.Save(db,book,latest)).Error==null,"zero cards allowed after widening");
    Assert((await OpportunityRuns.Detail(db,book,old.Id))!=null,"original retained");
    Console.WriteLine("PostgreSQL and research checks passed.");
}
finally
{
    await db.Database.EnsureDeletedAsync();
}
