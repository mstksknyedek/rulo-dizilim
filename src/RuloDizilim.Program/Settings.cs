using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RuloDizilim.Cli;

namespace RuloDizilim.Program;

public static class Log
{
    public static string? File { get; set; }
    public static void Write(string text)
    {
        if (File == null) return;
        try { System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public static class CdrFiles
{
    /// <summary>En yeni 60 .cdr dosyası. CorelDRAW'un yedekleri ve geçici dosyaları gösterilmez.</summary>
    public static List<DrawingFile> List(string folder) => !Directory.Exists(folder) ? new() :
        Files(new DirectoryInfo(folder), 2)
            .Where(f => f.Extension.Equals(".cdr", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith("Backup_of_", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith('~'))
            .OrderByDescending(f => f.LastWriteTime).Take(60)
            .Select(f => new DrawingFile(f.FullName, Path.GetFileNameWithoutExtension(f.Name), f.LastWriteTime)).ToList();

    /// <summary>CorelDRAW X4'ten beri .cdr bir zip'tir ve içinde küçük bir önizleme durur. Yoksa ya da okunamazsa null.</summary>
    public static (byte[] Image, string Type)? Preview(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(f, ZipArchiveMode.Read);
            foreach (var e in zip.Entries.Where(e => Small.IsMatch(e.FullName) && e.Length is > 0 and < 8_000_000).OrderBy(e => e.Length))
            {
                using var from = e.Open();
                var to = new MemoryStream();
                from.CopyTo(to);
                var b = to.ToArray();
                string? type = b.Length < 4 ? null : (b[0], b[1]) switch { (0x89, 0x50) => "image/png", (0xFF, 0xD8) => "image/jpeg", (0x42, 0x4D) => "image/bmp", _ => null };
                if (type != null) return (b, type);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { }
        return null;
    }

    private static readonly Regex Small = new(@"(^|/)(thumbnail|page1)\.(png|bmp|jpe?g)$", RegexOptions.IgnoreCase);

    /// <summary>En çok iki alt klasör derine iner; girilemeyen, gizli ve sistem klasörleri atlanır.</summary>
    private static IEnumerable<FileInfo> Files(DirectoryInfo dir, int depth)
    {
        bool Seen(FileSystemInfo f) => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
        FileInfo[] files; DirectoryInfo[] inner;
        try { files = dir.GetFiles("*.cdr"); inner = depth > 0 ? dir.GetDirectories() : Array.Empty<DirectoryInfo>(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<FileInfo>(); }
        return files.Where(Seen).Concat(inner.Where(Seen).SelectMany(d => Files(d, depth - 1)));
    }
}

/// <summary>Ustanın ayarları: iş klasörü, şifre ve kurallar.json (komut satırı aracıyla aynı biçim).</summary>
public sealed class Settings
{
    public sealed record MaterialForm(string? Kod, string Ad, List<double> Enler, double Bosluk, double Bindirme, double Bitis, double Pay, string? NotAdlari = null, int? Dpi = null);
    public sealed record Form(string Klasor, string? YeniSifre, List<MaterialForm> Malzemeler);
    private sealed record State(string Folder, string? Pin, bool GapZero = false);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly (string Kod, string Ad)[] Suggested =
        { ("FOLYO", "Folyo"), ("OWV", "One way"), ("BRANDA", "Branda"), ("MESH", "Mesh"), ("KUMLAMA", "Kumlama") };

    /// <summary>Tasarımcıların notlarda bu malzemeler için yazdığı bilinen adlar.</summary>
    private static readonly Dictionary<string, string> Known = new()
    {
        ["FOLYO"] = "folyo", ["OWV"] = "one way, oneway, owv, vision, delikli folyo", ["BRANDA"] = "branda", ["MESH"] = "mesh, delikli branda", ["KUMLAMA"] = "kumlama, buzlu folyo"
    };

    /// <summary>Yakından bakılan malzemede yüksek, uzaktan bakılanda daha düşük.</summary>
    public static int Dpi(MaterialRule r) => r.PrintDpi ?? DefaultDpi(r.Id);
    public const int MinDpi = 30, MaxDpi = 400;
    private static int DefaultDpi(string kod) => kod switch { "FOLYO" or "KUMLAMA" => 200, "MESH" => 100, _ => 150 };

    private static string NamesOf(MaterialRule r) => r.NoteNames != null ? string.Join(", ", r.NoteNames) : Known.GetValueOrDefault(r.Id, r.Name.ToLower(CultureInfo.GetCultureInfo("tr-TR")));

    /// <summary>Rulo eni girilmemiş malzemeler de tanınır; yoksa "delikli branda" notu "branda" sanılırdı.</summary>
    public List<Notes.Name> NoteNames
    {
        get
        {
            var list = rules.SelectMany(r => NamesOf(r).Split(',').Append(r.Name).Select(n => new Notes.Name(r.Id, n.Trim()))).ToList();
            foreach (var (kod, names) in Known) if (rules.All(r => r.Id != kod)) list.AddRange(names.Split(',').Select(n => new Notes.Name(kod, n.Trim())));
            return list.Where(n => n.Text.Length > 0).GroupBy(n => (n.Material, Notes.Plain(n.Text))).Select(g => g.First()).ToList();
        }
    }

    /// <summary>Ayarların ve kayıtların durduğu klasör.</summary>
    public string Dir { get; }
    private readonly string stateFile, rulesFile;
    private State state = new("", null);
    private List<MaterialRule> rules = new();

    public Settings(string dir)
    {
        Directory.CreateDirectory(Dir = dir);
        stateFile = Path.Combine(dir, "ayarlar.json");
        rulesFile = Path.Combine(dir, "kurallar.json");
        if (File.Exists(stateFile)) state = JsonSerializer.Deserialize<State>(File.ReadAllText(stateFile)) ?? state;
        if (!File.Exists(rulesFile)) return;
        rules = InputFiles.ReadRules(File.ReadAllText(rulesFile));
        if (state.GapZero || state.Folder.Length == 0) return;
        // 0.6 öncesinde hazır gelen boşluk 1 cm'di; atölye genelde dip dibe diziyor. Bir kez çevrilir, elle değiştirilmiş değere dokunulmaz.
        var json = JsonNode.Parse(File.ReadAllText(rulesFile))!;
        foreach (var m in json["malzemeler"]!.AsArray()) if ((double?)m!["boslukCm"] == 1) m["boslukCm"] = 0;
        File.WriteAllText(rulesFile, json.ToJsonString(Json), new UTF8Encoding(false));
        rules = InputFiles.ReadRules(File.ReadAllText(rulesFile));
        state = state with { GapZero = true };
        File.WriteAllText(stateFile, JsonSerializer.Serialize(state, Json), new UTF8Encoding(false));
    }

    public string Folder => state.Folder;
    public bool HasPin => state.Pin != null;
    /// <summary>Rulo eni girilmemiş malzeme operatöre gösterilmez.</summary>
    public List<MaterialRule> Materials => rules.Where(r => r.Rolls.Count > 0).ToList();
    public bool Ready => Materials.Count > 0 && Folder.Length > 0;

    public bool PinMatches(string? pin)
    {
        if (state.Pin == null) return true;
        var p = state.Pin.Split(':');
        return Sistem.FromHex(p[1]).SequenceEqual(Hash(pin ?? "", Sistem.FromHex(p[0])));
    }

    private static byte[] Hash(string pin, byte[] salt)
    {
        using var h = new Rfc2898DeriveBytes(pin, salt, 100_000, HashAlgorithmName.SHA256);
        return h.GetBytes(32);
    }

    public Form Read()
    {
        var list = rules.Select(r => new MaterialForm(r.Id, r.Name, r.Rolls.Select(x => x.WidthCm).ToList(), r.GapCm, r.OverlapCm, r.FinishCm,
            r.Rolls.Count > 0 ? r.Rolls[0].EdgeLeftCm : 1, NamesOf(r), Dpi(r))).ToList();
        if (list.Count == 0) list = Suggested.Select(s => new MaterialForm(s.Kod, s.Ad, new(), 0, 1.5, 0, 1, Known[s.Kod], DefaultDpi(s.Kod))).ToList();
        return new Form(Folder, null, list);
    }

    /// <summary>Hata varsa hiçbir şey yazılmaz ve hata metinleri döner.</summary>
    public List<string> Save(Form f, bool checkFolder = true)
    {
        var errors = new List<string>();
        string folder = (f.Klasor ?? "").Trim().Trim('"');
        if (checkFolder && !Directory.Exists(folder)) errors.Add("İşlerin durduğu klasör bulunamadı: " + folder);
        if (!HasPin && string.IsNullOrEmpty(f.YeniSifre)) errors.Add("Ayarlar için 4 rakamlı bir şifre belirleyin.");
        if (!string.IsNullOrEmpty(f.YeniSifre) && !(f.YeniSifre.Length == 4 && f.YeniSifre.All(c => c is >= '0' and <= '9'))) errors.Add("Şifre 4 rakam olmalı.");
        var mats = f.Malzemeler.Where(m => m.Ad.Trim().Length > 0).ToList();
        if (!mats.Any(m => m.Enler.Count > 0)) errors.Add("En az bir malzemenin rulo enini yazın.");
        foreach (var m in mats)
        {
            if (m.Enler.Any(e => e is < 20 or > 600)) errors.Add($"{m.Ad}: rulo eni 20 ile 600 cm arasında olmalı.");
            if (new[] { m.Bosluk, m.Bindirme, m.Bitis, m.Pay }.Any(v => v is < 0 or > 30)) errors.Add($"{m.Ad}: paylar 0 ile 30 cm arasında olmalı.");
            if (m.Dpi is < MinDpi or > MaxDpi) errors.Add($"{m.Ad}: baskı kalitesi {MinDpi} ile {MaxDpi} dpi arasında olmalı.");
        }
        if (mats.GroupBy(m => m.Ad.Trim().ToLower(CultureInfo.GetCultureInfo("tr-TR"))).Any(g => g.Count() > 1)) errors.Add("Aynı ad iki malzemeye verilmiş.");
        if (errors.Count > 0) return errors;

        // Elle eklenmiş ileri ayarlar (m2Fiyati, esitParca...) korunur.
        var old = File.Exists(rulesFile) ? JsonNode.Parse(File.ReadAllText(rulesFile))?["malzemeler"]?.AsArray() : null;
        var used = mats.Where(m => !string.IsNullOrEmpty(m.Kod)).Select(m => m.Kod!).ToHashSet();
        var array = new JsonArray();
        foreach (var m in mats)
        {
            string kod = m.Kod ?? "";
            for (int n = 1; kod.Length == 0; n++) if (used.Add("M" + n)) kod = "M" + n;
            var prev = old?.FirstOrDefault(x => (string?)x?["kod"] == kod)?.AsObject();
            var node = prev?.DeepClone().AsObject() ?? new JsonObject();
            node["kod"] = kod; node["ad"] = m.Ad.Trim();
            node["boslukCm"] = m.Bosluk; node["bindirmeCm"] = m.Bindirme; node["bitisPayiCm"] = m.Bitis;
            node.Remove("dpi"); if (m.Dpi != null) node["dpi"] = m.Dpi;
            node.Remove("notAdlari"); // boşsa bilinen adlara dönülür
            if (m.NotAdlari != null)
                node["notAdlari"] = new JsonArray(m.NotAdlari.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
            var rolls = new JsonArray();
            foreach (double en in m.Enler.Distinct().OrderBy(e => e))
            {
                var roll = prev?["rulolar"]?.AsArray().FirstOrDefault(r => (double?)r?["enCm"] == en)?.DeepClone().AsObject() ?? new JsonObject();
                roll["enCm"] = en; roll["solPayCm"] = m.Pay; roll["sagPayCm"] = m.Pay;
                rolls.Add(roll);
            }
            node["rulolar"] = rolls;
            array.Add(node);
        }
        string json = new JsonObject { ["malzemeler"] = array }.ToJsonString(Json);
        var parsed = InputFiles.ReadRules(json);
        string? pin = state.Pin;
        if (!string.IsNullOrEmpty(f.YeniSifre)) 
        {
            var salt = new byte[16];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
            pin = Sistem.Hex(salt) + ":" + Sistem.Hex(Hash(f.YeniSifre!, salt));
        }
        File.WriteAllText(rulesFile, json, new UTF8Encoding(false));
        state = new State(folder, pin, true);
        File.WriteAllText(stateFile, JsonSerializer.Serialize(state, Json), new UTF8Encoding(false));
        rules = parsed;
        return errors;
    }
}
