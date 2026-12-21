// 第 1 天：抓某一天的上市行情 + 三大法人，存成 data/daily/yyyy-MM-dd.json
// 用法：dotnet run -- 2026-12-18
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

var date = args.Length > 0
    ? DateOnly.ParseExact(args[0], "yyyy-MM-dd", CultureInfo.InvariantCulture)
    : DateOnly.FromDateTime(DateTime.Today);
var ymd = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 StockWatch");

const string Base = "https://www.twse.com.tw/rwd/zh";

using var quotes = await GetJson($"{Base}/afterTrading/MI_INDEX?date={ymd}&type=ALLBUT0999&response=json");
await Task.Delay(5000); // 放慢請求，避免被擋
using var insti = await GetJson($"{Base}/fund/T86?date={ymd}&selectType=ALLBUT0999&response=json");

if (!IsOk(quotes) || !IsOk(insti))
{
    Console.WriteLine($"{date:yyyy-MM-dd} 沒有完整資料（假日或尚未公布），不存檔。");
    return 1;
}

// 三大法人：代號 -> 合計買賣超股數
var net = new Dictionary<string, long>();
foreach (var r in Rows(insti.RootElement))
{
    var v = Num(r["三大法人買賣超股數"]);
    if (v is not null) net[r["證券代號"].Trim()] = (long)v.Value;
}

// 行情在多個表格之中，找出有「證券代號」和「收盤價」的那一個
var table = quotes.RootElement.GetProperty("tables").EnumerateArray()
    .First(t => HasField(t, "證券代號") && HasField(t, "收盤價"));

var stocks = Rows(table)
    .Where(r => IsCommonStock(r["證券代號"].Trim()))
    .Select(r =>
    {
        var code = r["證券代號"].Trim();
        return new Stock(
            code,
            r["證券名稱"].Trim(),
            Num(r["開盤價"]),
            Num(r["最高價"]),
            Num(r["最低價"]),
            Num(r["收盤價"]),
            (long)(Num(r["成交股數"]) ?? 0),
            net.TryGetValue(code, out var n) ? n : 0);
    })
    .ToList();

Directory.CreateDirectory(Path.Combine("data", "daily"));
var path = Path.Combine("data", "daily", $"{date:yyyy-MM-dd}.json");
var options = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
};
await File.WriteAllTextAsync(path, JsonSerializer.Serialize(stocks, options));
Console.WriteLine($"已存 {stocks.Count} 檔 -> {path}");
return 0;

async Task<JsonDocument> GetJson(string url) =>
    JsonDocument.Parse(await http.GetStringAsync(url));

static bool IsOk(JsonDocument d) =>
    d.RootElement.TryGetProperty("stat", out var s) && s.GetString() == "OK";

static bool HasField(JsonElement table, string name) =>
    table.TryGetProperty("fields", out var f) &&
    f.EnumerateArray().Any(x => x.GetString() == name);

// 把 fields + data 轉成「欄位名稱 -> 值」
static IEnumerable<Dictionary<string, string>> Rows(JsonElement table)
{
    var fields = table.GetProperty("fields").EnumerateArray()
        .Select(x => x.GetString()!).ToArray();

    foreach (var row in table.GetProperty("data").EnumerateArray())
    {
        var values = row.EnumerateArray().Select(x => x.ToString()).ToArray();
        yield return fields.Zip(values).ToDictionary(p => p.First, p => p.Second);
    }
}

// 去掉千分位；"--"（當天沒成交）回傳 null
static decimal? Num(string s) =>
    decimal.TryParse(s.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
        ? v : null;

// 普通股：4 碼數字，排除 00 開頭（ETF）和 91 開頭（TDR）
static bool IsCommonStock(string code) =>
    code.Length == 4 && code.All(char.IsAsciiDigit) &&
    !code.StartsWith("00") && !code.StartsWith("91");

record Stock(string Code, string Name, decimal? Open, decimal? High, decimal? Low,
             decimal? Close, long Volume, long InstNet);
