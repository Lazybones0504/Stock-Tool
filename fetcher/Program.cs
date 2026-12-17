using System.Text.Json;

var outPath = args.Length > 0 ? args[0] : "docs/data.json";
using var http = new HttpClient();
http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");

// 1) 加權指數與成交金額：證交所 FMTQIK（每月一包），抓最近 4 個月
var taiex = new SortedDictionary<string, (double idx, double amt)>();
for (int i = 3; i >= 0; i--)
{
    var d = DateTime.Today.AddMonths(-i);
    var url = $"https://www.twse.com.tw/rwd/zh/afterTrading/FMTQIK?date={d:yyyyMM}01&response=json";
    try
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        if (!doc.RootElement.TryGetProperty("data", out var rows)) continue;
        foreach (var r in rows.EnumerateArray())
        {
            // 欄位：日期(民國), 成交股數, 成交金額, 成交筆數, 發行量加權股價指數, 漲跌點數
            var parts = r[0].GetString()!.Split('/');
            var date = $"{int.Parse(parts[0]) + 1911}-{parts[1]}-{parts[2]}";
            double amt = double.Parse(r[2].GetString()!.Replace(",", ""));
            double idx = double.Parse(r[4].GetString()!.Replace(",", ""));
            taiex[date] = (idx, amt);
        }
    }
    catch (Exception e) { Console.WriteLine($"TWSE {d:yyyyMM} failed: {e.Message}"); }
    await Task.Delay(3000); // 避免被限流
}

// 2) USD/TWD：Yahoo（非官方，可能變動；可改用央行資料）
var fx = new Dictionary<string, double>();
try
{
    var u = "https://query1.finance.yahoo.com/v8/finance/chart/TWD=X?range=6mo&interval=1d";
    using var doc = JsonDocument.Parse(await http.GetStringAsync(u));
    var res = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
    var ts = res.GetProperty("timestamp").EnumerateArray().ToArray();
    var close = res.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close").EnumerateArray().ToArray();
    for (int i = 0; i < ts.Length; i++)
    {
        if (close[i].ValueKind != JsonValueKind.Number) continue;
        var day = DateTimeOffset.FromUnixTimeSeconds(ts[i].GetInt64()).AddHours(8).ToString("yyyy-MM-dd");
        fx[day] = close[i].GetDouble();
    }
}
catch (Exception e) { Console.WriteLine($"FX failed: {e.Message}"); }

// 3) 以共同交易日對齊
var days = taiex.Keys.Where(fx.ContainsKey).ToList();
if (days.Count < 10) { Console.WriteLine("資料不足，不寫入。"); return; }

var idxS = days.Select(d => taiex[d].idx).ToArray();
var fxS = days.Select(d => fx[d]).ToArray();
var amtS = days.Select(d => taiex[d].amt).ToArray();

static double Corr(double[] a, double[] b)
{
    double ma = a.Average(), mb = b.Average(), s = 0, va = 0, vb = 0;
    for (int i = 0; i < a.Length; i++)
    { s += (a[i] - ma) * (b[i] - mb); va += Math.Pow(a[i] - ma, 2); vb += Math.Pow(b[i] - mb, 2); }
    return s / Math.Sqrt(va * vb);
}

var output = new
{
    updated = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd HH:mm"),
    dates = days,
    taiex = idxS,
    volume = amtS,
    usdtwd = fxS,
    corr = new { taiex_fx = Corr(idxS, fxS), volume_fx = Corr(amtS, fxS) }
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
File.WriteAllText(outPath, JsonSerializer.Serialize(output));
Console.WriteLine($"OK {days.Count} days");

