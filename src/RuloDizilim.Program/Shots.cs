using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RuloDizilim.Program;

/// <summary>Dosyanın bütününün resmi: küçüğü listede, sayfalar büyütünce görünür.</summary>
public sealed record Overview(byte[] Small, List<byte[]> Pages, string Type)
{
    /// <summary>Grafikerin parçaların dışına yazdıkları, okuma sırasıyla.</summary>
    public List<string> Notes { get; init; } = new();
    /// <summary>Her sayfa resminin gösterdiği alan, cm.</summary>
    public List<Area> Areas { get; init; } = new();
    public sealed record Area(int Page, double X, double Y, double W, double H);

    /// <summary>Yukarıdan aşağıya, soldan sağa; aynı yazı bir kez.</summary>
    public static List<string> InOrder(IEnumerable<DrawnNote> notes) => notes.Where(n => n.Text.Trim().Length > 1).OrderBy(n => n.Page).ThenByDescending(n => Math.Floor(n.Box.Top / 10)).ThenBy(n => n.Box.X)
        .Select(n => n.Text.Trim() is { Length: > 300 } t ? t.Substring(0, 300) + "…" : n.Text.Trim()).Distinct().Take(80).ToList();
}

/// <summary>
/// CorelDRAW'dan alınan genel görünümleri diskte saklar; dosya değişmedikçe yeniden alınmaz.
/// Resmi alınırken programı kilitleyen ya da hata veren dosya işaretlenir, bir daha kendiliğinden denenmez.
/// </summary>
public sealed class Shots
{
    private const int Keep = 300;
    private static readonly (string Ext, string Type)[] Types = { (".png", "image/png"), (".svg", "image/svg+xml") };
    private readonly string dir;
    private const string NotesFile = "yazilar.json";
    private readonly Dictionary<string, int> pages = new();
    private readonly Dictionary<string, Told> notes = new();
    private sealed record Told(List<string> Notes, List<Overview.Area> Areas);

    public Shots(string dir)
    {
        this.dir = dir;
        try
        {
            Directory.CreateDirectory(dir);
            foreach (string half in Directory.GetDirectories(dir, "*.yarim")) Directory.Delete(half, true);
            foreach (var old in new DirectoryInfo(dir).GetDirectories().OrderByDescending(d => d.CreationTimeUtc).Skip(Keep)) old.Delete(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Önizleme klasörü: " + e.Message); }
    }

    public static string KeyOf(DrawingFile f) => Sistem.Sha256Hex(Encoding.UTF8.GetBytes(f.Path + "|" + f.Modified.Ticks.ToString(CultureInfo.InvariantCulture)))[..24];

    /// <summary>Kaç sayfanın resmi var; 0 ise henüz alınmamış.</summary>
    public int Pages(string key)
    {
        lock (pages)
        {
            if (pages.TryGetValue(key, out int n)) return n;
            string d = Path.Combine(dir, key);
            return pages[key] = Directory.Exists(d) ? Math.Max(0, Directory.GetFiles(d).Count(f => Types.Any(t => t.Ext == Path.GetExtension(f))) - 1) : 0;
        }
    }

    public List<string> Notes(string key) => Tell(key).Notes;
    public List<Overview.Area> Areas(string key) => Tell(key).Areas;

    private Told Tell(string key)
    {
        lock (pages)
        {
            if (notes.TryGetValue(key, out var n)) return n;
            string f = Path.Combine(dir, key, NotesFile);
            try { n = File.Exists(f) ? JsonSerializer.Deserialize<Told>(File.ReadAllText(f)) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { n = null; }
            return notes[key] = n ?? new(new(), new());
        }
    }

    /// <param name="page">0: listedeki küçük resim; 1'den başlayarak sayfalar.</param>
    public (byte[] Image, string Type)? Get(string key, int page)
    {
        foreach (var (ext, type) in Types)
        {
            string f = Path.Combine(dir, key, page + ext);
            try { if (File.Exists(f)) return (File.ReadAllBytes(f), type); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    public void Save(string key, Overview o)
    {
        // Yarım kalan resim takımı gösterilmesin: hepsi yazılınca adı değişir.
        string half = Path.Combine(dir, key + ".yarim"), full = Path.Combine(dir, key), ext = Types.First(t => t.Type == o.Type).Ext;
        Directory.CreateDirectory(half);
        for (int i = 0; i <= o.Pages.Count; i++) File.WriteAllBytes(Path.Combine(half, i + ext), i == 0 ? o.Small : o.Pages[i - 1]);
        File.WriteAllText(Path.Combine(half, NotesFile), JsonSerializer.Serialize(new Told(o.Notes, o.Areas)));
        if (Directory.Exists(full)) Directory.Delete(full, true);
        Directory.Move(half, full);
        lock (pages) { pages[key] = o.Pages.Count; notes[key] = new(o.Notes, o.Areas); }
    }

    private string Mark(string key) => Path.Combine(dir, key + ".olmadi");
    public bool Failed(string key) => File.Exists(Mark(key));
    public void Begin(string key) => File.WriteAllText(Mark(key), "");
    public void End(string key) => File.Delete(Mark(key));
}
