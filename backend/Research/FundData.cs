using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace Roadmap.Api.Research;

public record FundData(DateOnly AsOf, Dictionary<string,decimal> Weights)
{
    public static readonly IReadOnlyDictionary<string,string> Urls = new Dictionary<string,string> {
        ["PPA"]="https://dng-api.invesco.com/cache/v1/accounts/en_US/shareclasses/46137V100/holdings/fund?idType=cusip&productType=ETF",
        ["SOXX"]="https://www.ishares.com/us/products/239705/ishares-semiconductor-etf/latest-holdings.csv",
        ["IHI"]="https://www.ishares.com/us/products/239516/ishares-u-s-medical-devices-etf/latest-holdings.csv",
        ["VOO"]="https://investor.vanguard.com/irr/funds/profile/0968-AdditionalFundData",
        ["XAR"]="https://www.ssga.com/library-content/products/fund-data/etfs/us/holdings-daily-us-en-xar.xlsx",
        ["QTUM"]="https://www.defianceetfs.com/qtum-full-holdings/"
    };
    public static IEnumerable<string[]> Csv(byte[] bytes)
    {
        using var parser = new TextFieldParser(new MemoryStream(bytes), Encoding.UTF8);
        parser.SetDelimiters(",");
        while (!parser.EndOfData && parser.ReadFields() is {} fields) yield return fields;
    }

    static IEnumerable<string[]> Sheet(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes));
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument Read(string path)
        {
            var entry = zip.GetEntry("xl/"+path+".xml");
            if (entry == null || entry.Length > 4_000_000) throw new InvalidDataException();
            using var stream = entry.Open();
            using var xml = System.Xml.XmlReader.Create(stream, new() { MaxCharactersInDocument=4_000_000 });
            return XDocument.Load(xml);
        }
        var labels = Read("sharedStrings").Descendants(ns+"si").Select(x=>x.Value).ToArray();
        foreach (var row in Read("worksheets/sheet1").Descendants(ns+"row"))
        {
            var fields = new string[8];
            foreach (var cell in row.Elements(ns+"c"))
            {
                var index = cell.Attribute("r")!.Value[0]-'A';
                if (index is <0 or >7) continue;
                var value = cell.Element(ns+"v")?.Value ?? "";
                fields[index] = (string?)cell.Attribute("t")=="s" ? labels[int.Parse(value)] : value;
            }
            yield return fields;
        }
    }

    public static FundData Parse(string symbol, byte[] bytes)
    {
        var weights = new Dictionary<string,decimal>();
        DateOnly date;
        static DateOnly Day(string value) => DateOnly.ParseExact(value.Trim(),
            ["MM/dd/yyyy","M/d/yyyy","yyyy-MM-dd","MMM d, yyyy","MMM dd, yyyy","dd-MMM-yyyy","d-MMM-yyyy"],
            CultureInfo.InvariantCulture,DateTimeStyles.None);
        void Add(string? ticker, string? value)
        {
            if (string.IsNullOrWhiteSpace(ticker) || string.IsNullOrWhiteSpace(value)) return;
            ticker = ticker.Trim().Replace('/','.');
            if (!Regex.IsMatch(ticker, @"^[A-Z0-9][A-Z0-9.\-]{0,14}( [A-Z]{2})?$")) return;
            var pct = decimal.Parse(value.TrimEnd('%'),NumberStyles.Float,CultureInfo.InvariantCulture);
            if (pct>0) weights[ticker]=weights.GetValueOrDefault(ticker)+pct;
        }

        switch(symbol)
        {
            case "VOO":
            case "PPA":
                using (var doc = JsonDocument.Parse(bytes))
                {
                    var root = doc.RootElement;
                    if (symbol=="PPA")
                    {
                        var rows = root.GetProperty("holdings");
                        if (root.GetProperty("cusip").GetString()!="46137V100" ||
                            root.GetProperty("totalNumberOfHoldings").GetInt32()!=rows.GetArrayLength()) throw new InvalidDataException();
                        date = Day(root.GetProperty("effectiveBusinessDate").GetString()!);
                        foreach(var row in rows.EnumerateArray())
                            if(row.GetProperty("securityTypeName").GetString()=="Common Stock")
                                Add(row.GetProperty("ticker").GetString(),row.GetProperty("percentageOfTotalNetAssets").ToString());
                    }
                    else
                    {
                        if(root.GetProperty("historicalPrice").GetProperty("ticker").GetString()!=symbol) throw new InvalidDataException();
                        var details=root.GetProperty("holdingDetails");
                        date=Day(details.GetProperty("asOfDate").GetString()!);
                        foreach(var row in details.GetProperty("equityHoldings").EnumerateArray())
                            if(row.TryGetProperty("ticker",out var t) && row.TryGetProperty("marketValuePercentage",out var w))
                                Add(t.GetString(),w.GetString());
                    }
                }
                break;
            case "IHI":
            case "SOXX":
                using(var lines=Csv(bytes).GetEnumerator())
                {
                    string[] Next()=>lines.MoveNext()?lines.Current:throw new InvalidDataException();
                    if(Next()[0]!=(symbol=="IHI"?"iShares U.S. Medical Devices ETF":"iShares Semiconductor ETF")) throw new InvalidDataException();
                    date=Day(Next()[1]);
                    string[] header;
                    do {header=Next();} while(header[0]!="Ticker");
                    int asset=Array.IndexOf(header,"Asset Class"), weight=Array.IndexOf(header,"Weight (%)");
                    while(lines.MoveNext() && lines.Current.Length==header.Length)
                        if(lines.Current[asset]=="Equity") Add(lines.Current[0],lines.Current[weight]);
                }
                break;
            case "XAR":
                var sheet=Sheet(bytes).ToList();
                if(sheet[1][1]!=symbol || sheet[3][1]!="Ticker" || sheet[3][4]!="Weight") throw new InvalidDataException();
                date=Day(sheet[2][1].Replace("As of ",""));
                foreach(var row in sheet.Skip(4))
                    if(row[1] is not ("USD" or "USD CASH") && row[0]?.Contains("CASH")!=true) Add(row[1],row[4]);
                break;
            case "QTUM":
                var html=Encoding.UTF8.GetString(bytes);
                if(!html.Contains("QTUM Full Holdings")) throw new InvalidDataException();
                date=Day(Regex.Match(html,@"Data as of ([0-9/]+)").Groups[1].Value);
                var table=html.Split("id=\"table-full-holdings\"",2)[1].Split("</table>",2)[0];
                foreach(var tr in table.Split("</tr>"))
                {
                    var cells=Regex.Matches(tr,@"<td[^>]*>([^<]*)</td>",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
                    if(cells.Count!=5) continue;
                    var name=cells[0].Groups[1].Value.Trim();
                    if(name is not ("EUR" or "JPY" or "TWD" or "USD" or "FGXXX")) Add(name,cells[3].Groups[1].Value);
                }
                break;
            default: throw new InvalidDataException();
        }
        if(date>Desk.Day || date<Desk.Day.AddDays(-65) || weights.Count<10 || weights.Values.Sum() is <90 or >101)
            throw new InvalidDataException("Invalid provider date or incomplete equity file");
        return new(date,weights);
    }
}
