using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

var outPath = args.Length > 0 ? args[0] : "docs/chips.json";
using var http = new HttpClient();
http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");

// 讀回舊資料，只補抓缺少的日期
var days = new SortedDictionary<string, JsonObject>();
var closed = new HashSet<string>();
if (File.Exists(outPath))
{
    try
    {
        var old = JsonNode.Parse(File.ReadAllText(outPath))!;
        foreach (var n in old["days"]?.AsArray() ?? new JsonArray())
            days[n!["date"]!.ToString()] = n.DeepClone().AsObject();
        foreach (var c in old["closed"]?.AsArray() ?? new JsonArray())
            closed.Add(c!.ToString());
    }
    catch (Exception e) { Console.WriteLine($"舊檔讀取失敗：{e.Message}"); }
}

var today = DateTime.UtcNow.AddHours(8).Date;
for (int i = 0; i < 25; i++)
{
    var d = today.AddDays(-i);
    if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
    var key = d.ToString("yyyy-MM-dd");
    if (closed.Contains(key)) continue;

    days.TryGetValue(key, out var rec);
    bool needInst = rec == null;
    bool needMargin = rec == null || rec["marginBal"] == null;
    if (!needInst && !needMargin) continue;
    if (!needInst && i > 3) continue; // 太舊且融資缺值，不再重抓

    // 1) 三大法人買賣金額統計表
    if (needInst)
    {
        var j = await GetJson($"https://www.twse.com.tw/rwd/zh/fund/BFI82U?dayDate={d:yyyyMMdd}&type=day&response=json");
        await Task.Delay(2500);
        if (j == null || j["stat"]?.ToString() != "OK" || j["data"] is not JsonArray rows)
        {
            if (d < today) closed.Add(key); // 過去日期查無資料視為休市
            continue;
        }
        double foreign = 0, trust = 0, dealer = 0, total = 0;
        bool hasTotal = false;
        foreach (var r in rows)
        {
            var name = r![0]!.ToString();
            var diff = ToYi(Num(r[3]!.ToString()));
            if (name.Contains("外資及陸資")) foreign += diff;
            else if (name.Contains("外資自營商")) foreign += diff;
            else if (name.Contains("投信")) trust += diff;
            else if (name.Contains("自營商")) dealer += diff; // 自行買賣 + 避險
            else if (name.Contains("合計")) { total = diff; hasTotal = true; }
        }
        if (!hasTotal) total = foreign + trust + dealer;
        rec = new JsonObject
        {
            ["date"] = key,
            ["foreign"] = Math.Round(foreign, 2),
            ["trust"] = Math.Round(trust, 2),
            ["dealer"] = Math.Round(dealer, 2),
            ["total"] = Math.Round(total, 2)
        };
        days[key] = rec;
    }

    // 2) 信用交易統計（融資）；通常比法人資料晚公布
    if (needMargin && rec != null)
    {
        var m = await GetJson($"https://www.twse.com.tw/rwd/zh/marginTrading/MI_MARGN?date={d:yyyyMMdd}&selectType=MS&response=json");
        await Task.Delay(2500);
        JsonArray? mrows = (m?["tables"]?[0]?["data"] as JsonArray) ?? (m?["creditList"] as JsonArray);
        if (m?["stat"]?.ToString() == "OK" && mrows != null)
        {
            foreach (var r in mrows)
            {
                var name = r![0]!.ToString();
                // 欄位：項目, 買進, 賣出, 現金(券)償還, 前日餘額, 今日餘額
                if (name.Contains("融資金額"))
                {
                    double prev = Num(r[4]!.ToString()), now = Num(r[5]!.ToString());
                    rec["marginBal"] = Math.Round(now / 1e5, 2);        // 仟元 -> 億元
                    rec["marginChg"] = Math.Round((now - prev) / 1e5, 2);
                }
                else if (name.Contains("融資"))
                {
                    double prev = Num(r[4]!.ToString()), now = Num(r[5]!.ToString());
                    rec["marginLots"] = now;                            // 張
                    rec["marginLotsChg"] = now - prev;
                }
            }
        }
        else Console.WriteLine($"{key} 融資尚無資料");
    }
}

if (days.Count == 0) { Console.WriteLine("無資料，不寫入。"); return; }

var arr = new JsonArray();
foreach (var k in days.Keys.OrderBy(x => x).TakeLast(30)) arr.Add(days[k]);
var closedArr = new JsonArray();
foreach (var c in closed.OrderBy(x => x).TakeLast(60)) closedArr.Add(c);
var root = new JsonObject
{
    ["updated"] = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd HH:mm"),
    ["closed"] = closedArr,
    ["days"] = arr
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
File.WriteAllText(outPath, root.ToJsonString());
Console.WriteLine($"OK {arr.Count} days");

async Task<JsonNode?> GetJson(string url)
{
    try { return JsonNode.Parse(await http.GetStringAsync(url)); }
    catch (Exception e) { Console.WriteLine($"{url} failed: {e.Message}"); return null; }
}

static double Num(string s)
{
    s = s.Replace(",", "").Replace("+", "").Trim();
    return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}

// 證交所 JSON 的金額單位是「元」；若已是億元則不轉換
static double ToYi(double v) => Math.Abs(v) > 1_000_000 ? v / 1e8 : v;
