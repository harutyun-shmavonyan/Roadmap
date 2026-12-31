namespace Roadmap.Api.Research;

public record Exposure(string Symbol, decimal Direct, decimal Indirect, decimal Total, int Funds)
{
    // Input weights and output contributions are percentage points of invested assets.
    public static Exposure[] Calculate(Dictionary<string,decimal> direct,
        Dictionary<string,Dictionary<string,decimal>> funds)
    {
        var indirect=new Dictionary<string,decimal>();
        var counts=new Dictionary<string,int>();
        foreach(var (fund,parts) in funds)
        {
            if (!direct.TryGetValue(fund,out var weight)) continue;
            foreach(var (symbol,pct) in parts)
            {
                indirect[symbol]=indirect.GetValueOrDefault(symbol)+weight*pct/100;
                counts[symbol]=counts.GetValueOrDefault(symbol)+1;
            }
        }
        // Unidentified residual fund assets remain uncovered. Do not scale them up.
        return direct.Keys.Except(funds.Keys).Union(indirect.Keys).Select(symbol=>{
            var d=direct.GetValueOrDefault(symbol);
            var i=indirect.GetValueOrDefault(symbol);
            return new Exposure(symbol,d,i,d+i,counts.GetValueOrDefault(symbol));
        }).OrderByDescending(x=>x.Total).ThenBy(x=>x.Symbol,StringComparer.Ordinal).ToArray();
    }
}
