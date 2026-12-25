using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RuloDizilim.Cli;

/// <summary>kurallar.json ve isler.csv dosyalarını okur.</summary>
public static class InputFiles
{
    /// <summary>Malzeme sütununda "-": bu grup basılmayacak (logo, ölçü yazısı gibi).</summary>
    public const string NotPrinted = "-";

#if NETFRAMEWORK
    private static readonly Encoding Turkish = Encoding.GetEncoding(1254);
#else
    private static readonly Encoding Turkish = CodePagesEncodingProvider.Instance.GetEncoding(1254)!;
#endif
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private sealed class RuleFile
    {
        [JsonPropertyName("malzemeler")] public List<MaterialDto> Materials { get; set; } = new();
    }

    private sealed class MaterialDto
    {
        [JsonPropertyName("kod")] public string Code { get; set; } = "";
        [JsonPropertyName("ad")] public string? Name { get; set; }
        [JsonPropertyName("notAdlari")] public List<string>? NoteNames { get; set; }
        [JsonPropertyName("rulolar")] public List<RollDto> Rolls { get; set; } = new();
        [JsonPropertyName("boslukCm")] public double Gap { get; set; } = 1;
        [JsonPropertyName("tasmaCm")] public double Bleed { get; set; }
        [JsonPropertyName("bitisPayiCm")] public double Finish { get; set; }
        [JsonPropertyName("bindirmeCm")] public double Overlap { get; set; } = 1.5;
        [JsonPropertyName("enDarKalanCm")] public double MinRemainder { get; set; } = 30;
        [JsonPropertyName("esitParca")] public bool Equal { get; set; }
        [JsonPropertyName("azEkIcinFarkYuzde")] public double FewerSeams { get; set; } = 10;
        [JsonPropertyName("dondurulebilir")] public bool Rotate { get; set; } = true;
        [JsonPropertyName("enUzunParcaCm")] public double? MaxPiece { get; set; }
        [JsonPropertyName("dpi")] public int? Dpi { get; set; }
    }

    private sealed class RollDto
    {
        [JsonPropertyName("enCm")] public double Width { get; set; }
        [JsonPropertyName("solPayCm")] public double Left { get; set; } = 1;
        [JsonPropertyName("sagPayCm")] public double Right { get; set; } = 1;
        [JsonPropertyName("basPayCm")] public double Start { get; set; }
        [JsonPropertyName("sonPayCm")] public double End { get; set; }
        [JsonPropertyName("m2Fiyati")] public double? Price { get; set; }
        [JsonPropertyName("kalanBoyCm")] public double? Available { get; set; }
    }

    /// <summary>
    /// UTF-8 okur. Türkçe Excel, CSV'yi Windows-1254 olarak kaydeder; dosya geçerli UTF-8 değilse o kabul edilir.
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return Turkish.GetString(bytes); }
    }

    public static List<MaterialRule> ReadRules(string json)
    {
        // Yanlış yazılan bir ayar sessizce yok sayılmasın.
        var opt = new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        var file = JsonSerializer.Deserialize<RuleFile>(json, opt) ?? new RuleFile();
        return file.Materials.Select(m => new MaterialRule
        {
            Id = m.Code, Name = m.Name ?? m.Code, NoteNames = m.NoteNames, GapCm = m.Gap, BleedCm = m.Bleed, FinishCm = m.Finish,
            OverlapCm = m.Overlap, MinRemainderCm = m.MinRemainder, FewerSeamsMaxExtraPercent = m.FewerSeams, AllowRotation = m.Rotate, MaxPieceLengthCm = m.MaxPiece, PrintDpi = m.Dpi,
            SplitPolicy = m.Equal ? SplitPolicy.Equal : SplitPolicy.FullPlusRemainder,
            Rolls = m.Rolls.Select(r => new RollSpec
            {
                WidthCm = r.Width, EdgeLeftCm = r.Left, EdgeRightCm = r.Right, LeadStartCm = r.Start, LeadEndCm = r.End,
                PricePerM2 = r.Price, AvailableLengthCm = r.Available
            }).ToList()
        }).ToList();
    }

    /// <summary>
    /// Noktalı virgüllü liste. Zorunlu başlıklar: ad, malzeme, en, boy. İsteğe bağlı: adet, dondurme (evet/hayir),
    /// yon (yanyana/ustuste), esit (evet/hayir), bol (evet/hayir), kalan (sol/sag).
    /// </summary>
    public static List<Job> ReadJobs(string csv, IReadOnlyList<MaterialRule> materials, List<string> errors, List<string>? skipped = null)
    {
        var lines = csv.TrimStart('\uFEFF').Split('\n').Select(l => l.Trim()).ToArray();
        int header = Array.FindIndex(lines, l => l.Length > 0 && !l.StartsWith('#'));
        var jobs = new List<Job>();
        if (header < 0) { errors.Add("İş listesi boş."); return jobs; }

        string[] known = { "ad", "malzeme", "en", "boy", "adet", "dondurme", "yon", "esit", "bol", "kalan" };
        var cols = lines[header].TrimEnd(';').Split(';').Select(Key).ToList();
        foreach (var c in cols.Where(c => !known.Contains(c))) errors.Add($"İş listesi: \"{c}\" başlığı tanınmıyor.");
        foreach (var c in known.Take(4).Where(c => !cols.Contains(c))) errors.Add($"İş listesi: \"{c}\" sütunu eksik.");
        if (errors.Count > 0) return jobs;

        for (int i = header + 1; i < lines.Length; i++)
        {
            if (lines[i].Length == 0 || lines[i].StartsWith('#')) continue;
            var f = lines[i].Split(';').Select(x => x.Trim()).ToArray();
            if (f.All(x => x.Length == 0)) continue; // Excel boş satırları ";;;;" olarak bırakır
            while (f.Length > cols.Count && f[^1].Length == 0) f = f.Take(f.Length - 1).ToArray();
            if (f.Length > cols.Count) { errors.Add($"Satır {i + 1}: fazla sütun var."); continue; }
            string Get(string name) { int k = cols.IndexOf(name); return k >= 0 && k < f.Length ? f[k] : ""; }

            string mat = Get("malzeme");
            if (mat == NotPrinted) { skipped?.Add(Get("ad").Length > 0 ? Get("ad") : "Satır " + (i + 1)); continue; }
            var material = materials.FirstOrDefault(m => Same(m.Id, mat) || Same(m.Name, mat));
            var job = new Job { Id = "S" + (i + 1), Name = Get("ad").Length > 0 ? Get("ad") : "Satır " + (i + 1), MaterialId = material?.Id ?? mat };
            if (Number(Get("en")) is not double w || Number(Get("boy")) is not double h)
            { errors.Add($"Satır {i + 1}: ölçü okunamadı."); continue; }
            job.WidthCm = w; job.HeightCm = h;
            if (Get("adet") is { Length: > 0 } q)
            {
                if (!int.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) { errors.Add($"Satır {i + 1}: adet okunamadı."); continue; }
                job.Quantity = n;
            }
            string? Choice(string col, params string[] allowed)
            {
                string v = Key(Get(col));
                if (v.Length == 0) return null;
                if (allowed.Contains(v)) return v;
                errors.Add($"Satır {i + 1}: {col} için \"{Get(col)}\" geçersiz ({string.Join("/", allowed)}).");
                return null;
            }
            if (Choice("dondurme", "evet", "hayir") is { } d) job.AllowRotation = d == "evet";
            if (Choice("esit", "evet", "hayir") is { } e) job.SplitPolicy = e == "evet" ? SplitPolicy.Equal : SplitPolicy.FullPlusRemainder;
            if (Choice("bol", "evet", "hayir") is { } b) job.AllowSplit = b == "evet";
            if (Choice("kalan", "sol", "sag") is { } k) job.RemainderAtStart = k == "sol";
            if (Choice("yon", "yanyana", "ustuste") is { } y) job.SplitDirection = y == "yanyana" ? SplitDirection.SideBySide : SplitDirection.Stacked;
            jobs.Add(job);
        }
        return jobs;
    }

    /// <summary>"Döndürme", "döndurme" ve "DONDURME" aynı başlık sayılır.</summary>
    private static string Key(string s) => s.Trim().ToLower(Tr)
        .Replace('ı', 'i').Replace('ö', 'o').Replace('ü', 'u').Replace('ş', 's').Replace('ğ', 'g').Replace('ç', 'c').Replace(" ", "");

    private static bool Same(string a, string b) => Key(a) == Key(b);

    /// <summary>119,7 ve 119.7 kabul edilir. İkisi birden varsa (1.200,5) belirsiz olduğu için reddedilir.</summary>
    private static double? Number(string s)
    {
        if (s.Contains(',') && s.Contains('.')) return null;
        return double.TryParse(s.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double d) ? d : null;
    }
}
