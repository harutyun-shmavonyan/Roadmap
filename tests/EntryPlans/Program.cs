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
