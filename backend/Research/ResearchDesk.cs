
    public static DateOnly Due(string job,DateOnly day)
    {
        int gap=job switch {"risk" or "audit"=>7,"allocation"=>31,"quarterly"=>92,"industry"=>4,
            "fundamentals"=>90,"valuation" or "challenge"=>30,_=>1};
        if(job=="industry") gap=day.DayOfWeek==DayOfWeek.Wednesday?3:4;
        return day.AddDays(gap);
    }
    public static string[] Missing(string sym,Written[] rows)
    {
        var gaps=new List<string>();
        var alert=rows.Where(r=>r.Job is "news" or "monitor" or "quarterly" && r.Note.Affected?.Contains(sym)==true)
            .Select(x=>x.Stamp).DefaultIfEmpty().Max();
        foreach(var job in Research)
        {
            var r=rows.FirstOrDefault(x=>x.Symbol==sym&&x.Job==job);
            if(r==null || r.Note.Status is "blocked" or "pending" || Due(job,r.Day)<=Day || r.Stamp<alert)gaps.Add(job);
        }
        return gaps.ToArray();
    }
    public static async Task<object> State(RoadmapDbContext db,Guid id,string? filter=null)
    {
        var b=await Book(db,id);
        var rows=await Read(db,id);
        var queue=b.Positions.Select(p=>{
            var symbol=p.Instrument.Symbol;
            var missing=Missing(symbol,rows);
            var list=rows.Where(x=>x.Symbol==symbol&&Research.Contains(x.Job)).ToList();
            var model=list.FirstOrDefault(x=>x.Job=="valuation")?.Note;
            var due=missing.Length>0?Day:list.Min(r=>Due(r.Job,r.Day));
            return new {symbol,p.Weight,p.Instrument.Type,p.Instrument.Currency,p.Instrument.LastPrice,p.Instrument.LastPriceDate,
                missing, due, updated=list.Select(x=>(DateOnly?)x.Day).Max(),method=model?.Method,
                values=model==null||model.Status is "blocked" or "pending"?Array.Empty<decimal>():Values(model)};
        }).OrderByDescending(x=>x.missing.Length>0).ThenBy(x=>x.due).ThenByDescending(x=>x.Weight).ToArray();
        var jobs=Jobs.Select(job=>{
            var day=rows.Where(r=>r.Job==job).Select(r=>(DateOnly?)r.Day).Max();
            var items=rows.Where(r=>r.Job==job&&r.Day==day).ToList();
            var gaps=Research.Contains(job)?queue.Count(x=>x.missing.Contains(job)):items.Count(x=>x.Note.Status is "blocked" or "pending");
            return new {job,day,due=day==null?Day:Due(job,day.Value),gaps,items=items.Count};
        }).ToArray();
        var latest=await db.InvestmentBriefs.AsNoTracking().Where(x=>x.PortfolioId==id&&x.RunKey.StartsWith("desk-"))
            .OrderByDescending(x=>x.Published).Select(x=>new{x.Id,x.Day,x.Published,x.RunKey}).FirstOrDefaultAsync();
        return new {day=Day,snapshotKey=ResearchBook.Capture(b).Key,queue,jobs,latest,
            rows=rows.DistinctBy(r=>(r.Job,r.Symbol)).Where(r=>filter==null || filter==r.Job || filter==r.Symbol).ToArray()};
    }
    public static async Task<object> Decide(RoadmapDbContext db,Guid id,Resolution b)
    {
        if(b.Day!=Day||!Identifier(b.Revision)||b.Decisions==null||b.Warnings==null||b.Sources is not {Length:>0}||
            b.Sources.Any(s=>!Valid(s))) return new {error="Check revision, date and sources"};
        var book=await Book(db,id);
        var rows=await Read(db,id);
        var calls=new List<Viewpoint>();
        var warnings=b.Warnings.ToList();
        var due=Jobs.Where(j=>j!="returns"&&!Research.Contains(j)).Where(j=>!rows.Any(r=>r.Job==j&&r.Symbol=="BOOK" &&
            r.Note.Status is not ("blocked" or "pending") && Due(j,r.Day)>Day)).ToArray();
        if(due.Length>0)warnings.Add("Missing or overdue work • "+string.Join(", ",due));
        foreach(var d in b.Decisions)
        {
            var symbol=d.Symbol;
            var h=book.Positions.FirstOrDefault(x=>x.Instrument.Symbol==symbol);
            var gaps=Missing(symbol,rows);
            Note? Get(string job)=>rows.FirstOrDefault(x=>x.Symbol==symbol&&x.Job==job)?.Note;
            var f=Get("fundamentals");
            var v=Get("valuation");
            var k=Get("challenge");
            var screen=Get("discovery");
            bool trade=d.Action is "buy" or "add" or "trim" or "exit";
            if(!Text(d.Reason)||!Text(d.Horizon,3)||!Text(d.Funding,8))return new {error=symbol+" · explain decision, horizon and funding"};
            if(gaps.Length>0 && d.Action is not ("review" or "watch"))return new {error=symbol+" · missing "+string.Join(", ",gaps)};
            if(trade && (due.Intersect(new[]{"news","monitor","risk","allocation"}).Any()||k?.Reviewer!="separate"||
                v?.Confidence=="low"||v?.Method=="fund"||!Text(d.Funding,40)||!Text(d.Reason,70)))
                return new {error=symbol+" · pending risk work, confidence, independent review or funding"};
            if(h==null&&d.Action=="buy"&&screen?.Status!="shortlist")return new {error="Screen new names first"};
            var anchor=f??screen??v;
            var values=v==null||gaps.Contains("valuation")?Array.Empty<decimal>():Values(v);
            var value=values.Length==3?new Scenarios(v!.Currency!,values[0],values[1],values[2],
                v.Confidence+" · "+v.Method+" · "+v.Unit+" · "+v.Finding):null;
            var sources=new[]{f,v,k,screen}.OfType<Note>().SelectMany(x=>x.Sources).DistinctBy(x=>x.Url).Take(20).ToArray();
            calls.Add(new Viewpoint(symbol,d.Action,d.Priority,d.Reason,anchor?.Quality??anchor?.Finding??"Research is pending.",
                k?.Finding??anchor?.Risk??"Insufficient verified evidence.",k?.Test??anchor?.Test??"Reassess after verified results.",
                anchor?.Catalyst??v?.Test??"Next financial disclosure",d.Horizon,sources,
                f==null?null:f.Finding+"\n"+f.Capital,v?.Test,d.Funding,null,value,value==null?null:v?.Dcf,
                h==null?v?.Price:null,h==null?v?.PriceDate:null,h==null?v?.Currency:null));
        }
        var open=book.Positions.Count(x=>Missing(x.Instrument.Symbol,rows).Length>0);
        if(open>0)warnings.Add($"{open} holdings need additional work. See Coverage for the missing steps.");
        return await ResearchBook.Publish(db,id,new BriefInput($"desk-{Day:yyyy-MM-dd}-{b.Revision}",b.SnapshotKey,Day,b.Headline,
            b.Summary,b.Macro,b.Risk,warnings.ToArray(),calls.ToArray(),b.Sources));
    }
}
