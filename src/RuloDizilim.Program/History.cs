using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RuloDizilim.Program;

/// <summary>Baskı dosyası alınmış işler. Dosyalar silinse de kayıt kalır; en yeni başta durur.</summary>
public sealed class History
{
    public sealed record Output(string Ad, string Malzeme, string Kod, double En, double Metre, int Dpi);
    /// <param name="Yol">Tasarım dosyası; bu listeden önce hazırlanmış işlerde boştur, onlar adıyla eşleştirilir.</param>
    /// <param name="Surum">Tasarımın basılan halinin son değişme zamanı (UTC).</param>
    /// <param name="Birlikte">Birkaç iş tek baskıda birleştirildiyse hepsi; o zaman Yol boştur.</param>
    public sealed record Entry(string Id, string Ad, string Yol, DateTime Surum, DateTime Zaman, string Klasor, List<Output> Dosyalar, List<Design>? Birlikte = null)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public IEnumerable<Design> Designs => Birlikte ?? new List<Design> { new(Ad, Yol, Surum) };
    }
    public sealed record Design(string Ad, string Yol, DateTime Surum)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string Key => Yol.Length > 0 ? Yol : Ad;
    }

    private const int Keep = 300;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Regex Folder = new(@"^(.+) (\d{4}-\d\d-\d\d \d\d-\d\d-\d\d)$"), Tif = new(@"^(.+) ([\d.]+)cm \d+ - ([\d.]+)m (\d+)dpi\.tif$");

    private readonly string file;
    private readonly object gate = new();
    private List<Entry> list = new();

    public History(string file, string outputDir, Func<string, (string Kod, string Ad)?> material)
    {
        this.file = file;
        if (File.Exists(file))
        {
            try { list = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(file)) ?? list; return; }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Log.Write("Geçmiş okunamadı, klasörden yeniden kuruluyor: " + e.Message); }
        }
        try { Import(outputDir, material); Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Geçmiş kurulamadı: " + e.Message); }
    }

    /// <summary>0.8'den önce hazırlanmış baskı dosyaları çıktı klasöründen tanınır.</summary>
    private void Import(string outputDir, Func<string, (string Kod, string Ad)?> material)
    {
        list = new();
        if (!Directory.Exists(outputDir)) return;
        double D(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        foreach (string dir in Directory.GetDirectories(outputDir))
        {
            var m = Folder.Match(Path.GetFileName(dir));
            if (!m.Success || !DateTime.TryParseExact(m.Groups[2].Value, "yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) continue;
            if (Directory.GetFiles(dir, "*.yarim").Length > 0) continue;
            var files = Directory.GetFiles(dir, "*.tif").Select(f => Tif.Match(Path.GetFileName(f))).Where(t => t.Success).Select(t =>
            {
                var known = material(t.Groups[1].Value);
                return new Output(t.Value, known?.Ad ?? t.Groups[1].Value, known?.Kod ?? "", D(t.Groups[2]), D(t.Groups[3]), (int)D(t.Groups[4]));
            }).ToList();
            if (files.Count > 0) list.Add(new Entry(IdOf(dir), m.Groups[1].Value, "", time.ToUniversalTime(), time, dir, files));
        }
        list = list.OrderByDescending(e => e.Zaman).Take(Keep).ToList();
    }

    public static string IdOf(string folder) => Sistem.Sha256Hex(Encoding.UTF8.GetBytes(folder))[..16];

    public void Add(Entry e)
    {
        lock (gate)
        {
            list = list.Prepend(e).Take(Keep).ToList();
            try { Save(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Write("Geçmiş yazılamadı: " + x.Message); }
        }
    }

    private void Save()
    {
        // Elektrik kesilirse eski liste kaybolmasın: önce yanına yazılır.
        File.WriteAllText(file + ".yeni", JsonSerializer.Serialize(list, Json), new UTF8Encoding(false));
        if (File.Exists(file)) File.Replace(file + ".yeni", file, null); else File.Move(file + ".yeni", file);
    }

    public List<Entry> All { get { lock (gate) return list; } }

    /// <summary>Bu tasarımın son baskı dosyası ve tasarımın o günden sonra değişip değişmediği.</summary>
    public static (Entry Entry, bool Changed)? Find(List<Entry> all, DrawingFile f)
    {
        string plain = SafeName(f.Name);
        var (entry, e) = all.SelectMany(x => x.Designs, (x, d) => (x, d)).FirstOrDefault(p => p.d.Yol.Length > 0 ? p.d.Yol.Equals(f.Path, StringComparison.OrdinalIgnoreCase) : p.d.Ad == plain);
        if (e == null) return null;
        double later = (f.Modified.ToUniversalTime() - e.Surum).TotalSeconds;
        return (entry, e.Yol.Length > 0 ? Math.Abs(later) > 3 : later > 3); // ağ klasörleri saniyeyi yuvarlayabilir
    }

    public static string SafeName(string name) => string.Concat(name.Split(Path.GetInvalidFileNameChars()));
}
