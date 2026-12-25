using System.Text;
using System.Text.Json;
using RuloDizilim;
using RuloDizilim.Cli;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 2 || args.Length > 3)
{
    Console.Error.WriteLine("Kullanım: rulo-dizilim <kurallar.json> <isler.csv> [cikti-klasoru]");
    return 2;
}

var errors = new List<string>();
var skipped = new List<string>();
List<MaterialRule> rules;
List<Job> jobs;
try
{
    rules = InputFiles.ReadRules(InputFiles.Decode(File.ReadAllBytes(args[0])));
    jobs = InputFiles.ReadJobs(InputFiles.Decode(File.ReadAllBytes(args[1])), rules, errors, skipped);
}
catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Dosya okunamadı: " + e.Message);
    return 2;
}

NestingResult? result = errors.Count == 0 ? Optimizer.Run(jobs, rules) : null;
if (result != null) errors.AddRange(result.Errors);
if (errors.Count > 0)
{
    // Eksik ya da hatalı dizilim hiç yazılmaz; yarım çıktı baskıya gidebilir.
    foreach (var e in errors) Console.Error.WriteLine("HATA  " + e);
    Console.Error.WriteLine("Çıktı üretilmedi.");
    return 1;
}

if (skipped.Count > 0) Console.WriteLine($"BİLGİ  {skipped.Count} satır basılmayacak olarak işaretli: {string.Join(", ", skipped)}");
foreach (var w in result!.Warnings) Console.WriteLine("UYARI  " + w);
var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
foreach (var m in result.Materials)
{
    int count = jobs.Where(j => j.MaterialId == m.Material.Id).Sum(j => j.Quantity);
    Console.WriteLine($"\n{m.Material.Name}  ({count} iş girdi, {count} iş yerleşti)");
    foreach (var c in m.Candidates)
        Console.WriteLine(string.Format(tr, "{0} {1,-16} {2,-18} {3,8:0.00} m²   fire %{4:0.0}{5}{6}{7}",
            c == m.Recommended ? "→" : " ",
            string.Join(" + ", c.Rolls.Select(r => r.Roll.WidthCm.ToString("0.#", tr))) + " cm",
            string.Join(" + ", c.Rolls.Select(r => (r.LengthCm / 100).ToString("0.00", tr) + " m")),
            c.TotalM2, c.WastePercent,
            c.PanelCount > 0 ? $"   {c.PanelCount} parça, {c.SeamCount} ek yeri" : "",
            c.Cost is double t ? "   " + t.ToString("N2", tr) : "",
            c.StockSufficient ? "" : "   STOK YETMİYOR"));
    foreach (var n in m.Notes) Console.WriteLine("  Not: " + n);
}

string dir = args.Length == 3 ? args[2] : "cikti";
Directory.CreateDirectory(dir);
File.WriteAllText(Path.Combine(dir, "sonuc.json"), ResultJson.Write(result));
File.WriteAllText(Path.Combine(dir, "rapor.html"), HtmlReport.Write(result, DateTime.Now));
Console.WriteLine($"\nRapor: {Path.GetFullPath(Path.Combine(dir, "rapor.html"))}");
return 0;
