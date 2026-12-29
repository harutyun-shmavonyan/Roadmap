using Roadmap.Api.Research;
using System.Text.Json;

var day = ResearchBook.Today;
var band = new EntryBand(90, 100, "The upper price preserves the required return. Below the floor recheck demand.", day);
var call = new Viewpoint("SAMPLE", "buy", "normal", "Change", "Thesis", "Bear", "Test", "Next", "One year", [],
    ReferencePrice: 95, PriceDate: day, Currency: "USD", Entry: band, Value: new Scenarios("USD",75,125,150,"Test"));
void Verify(Viewpoint c, bool expected, Holding? held=null) {
    var error = ResearchBook.CheckEntry(c,held,day);
    if ((error==null)!=expected) throw new Exception(error??"Should reject "+Desk.J(c));
}
Verify(call,true);
Verify(call with {Entry=null},false);
Verify(call with {Action="watch",Entry=null},true);
Verify(call with {Action="hold"},false);
Verify(call with {Action="add",ReferencePrice=null},true,new Holding("SAMPLE",1,2,"USD",100,day.ToString("yyyy-MM-dd")));
Verify(call with {Action="add",ReferencePrice=null},false,new Holding("SAMPLE",1,2,"USD",101,day.ToString("yyyy-MM-dd")));
foreach(var invalid in new[]{ band with {Low=100},band with {High=125},band with {Low=0},band with {High=97.12345m},
    band with {ValidThrough=day.AddDays(1)},band with {ValidThrough=day.AddDays(-1)},band with {Rationale=" "}})
    Verify(call with {Entry=invalid},false);
foreach(var quote in new[]{89,101}) Verify(call with {ReferencePrice=quote},false);
var old=JsonSerializer.Deserialize<Verdict>("""{"symbol":"SAMPLE","action":"watch","priority":"normal","reason":"reason","funding":"cash","horizon":"year"}""",ResearchBook.Json)!;
if (old.Entry!=null || JsonSerializer.Deserialize<Verdict>(Desk.J(old with {Entry=band}),ResearchBook.Json)?.Entry!=band)
    throw new Exception("Committee input round trip failed");
var brief = new BriefInput("run","key",day,"Test","Summary","Macro","Risk",[],[call],[]);
if(ResearchBook.Parse(Desk.J(brief)).Calls.Single().Entry!=band)throw new Exception("Missing entry on readback");
Console.WriteLine("Entry validation and report compatibility passed");

Verify(call with { Entry=band with {ValidThrough=null}, CloseOn=day.AddDays(3) },true);
Verify(call with { CloseOn=day },false);
Verify(call with { CloseWhen="unclear" },false);
Verify(call with { Action="watch",Entry=null,CloseOn=day.AddDays(-1) },false);
var original = new Roadmap.Api.Entities.InvestmentBrief {
    Report=Desk.J(brief with {Calls=[call,call with { Symbol="WATCH",Action="watch",Entry=null,CloseWhen="Sales decline for two quarters." },
        call with {Symbol="DATED",Action="watch",CloseOn=day.AddDays(2)}]}),
    Snapshot=Desk.J(new Snapshot("s","USD",null,null,[]))
};
var open = ResearchBook.OpenIdeas(original,day.AddDays(1));
if(open.Length!=3 || open[1].CloseWhen!="Sales decline for two quarters.") throw new Exception("Lost ideas at midnight");
var next = brief with {Day=day.AddDays(1), Calls=[]};
var carry = ResearchBook.Carry(open,next);
var second = new Roadmap.Api.Entities.InvestmentBrief {
    Report=Desk.J(next), Snapshot=Desk.J(new Snapshot("s","USD",null,null,[],carry.Continuing))
};
var live = ResearchBook.OpenIdeas(second,day.AddDays(2));
if(live.Length!=2 || live.Any(i=>i.BriefId!=original.Id || i.Symbol=="DATED")) throw new Exception("Incorrect carry or date closure");
var closed = new ClosedIdea("WATCH","Two filings confirm the decline.",[new Citation("Report","https://example.com",day)]);
if(ResearchBook.Carry(live,next with {ClosedIdeas=[closed with {Sources=[]}]}).Error==null ||
    ResearchBook.Carry(live,next with {ClosedIdeas=[closed,closed]}).Error==null ||
    ResearchBook.Carry(live,next with {ClosedIdeas=[closed with {Symbol="UNKNOWN"}]}).Error==null)
    throw new Exception("Unsupported closure");
var replaced = ResearchBook.Carry(live,next with {Calls=[call with {Action="hold",Entry=null}],ClosedIdeas=[closed]});
if(replaced.Error!=null || replaced.Continuing.Length!=0)throw new Exception("Replacement or confirmed close failed");
if(ResearchBook.Carry(open,next with {Calls=[call with {Action="watch"}]}).Continuing.Any(x=>x.Symbol==call.Symbol))
    throw new Exception("Duplicate idea after update");
Console.WriteLine("Opportunity persistence and closure checks passed");
