using System.Text;

namespace RuloDizilim.Program;

/// <summary>Çizimdeki bir baskı grubu. Ölçüler dış çizgi hariç net santimetredir.</summary>
public sealed record DrawnGroup(string Name, double WidthCm, double HeightCm, byte[] Image, string ImageType, string? Note = null)
{
    public int Page { get; init; } = 1;
    public Box Box { get; init; }
    /// <summary>Dış çizgisiyle birlikte kapladığı yer; resim bu alanı gösterir.</summary>
    public Box Outer { get; init; }
    /// <summary>Dosya baskı için yeniden açıldığında aynı grubu bulmaya yarar.</summary>
    public int Order { get; init; }
    /// <summary>Yalnızca fotoğraftan oluşan grup; notu da yoksa montaj görseli sayılır.</summary>
    public bool PhotoOnly { get; init; }
    /// <summary>Üstünde baskı yazısı olmayan grupsuz parça: basılmaz, ama gözden kaçmasın diye resmiyle gösterilir.</summary>
    public bool Leftover { get; init; }
    /// <summary>Doluysa iş kendiliğinden kabul edilmez, sorulur.</summary>
    public string? Doubt { get; init; }
}

/// <summary>Bir dosyadan okunanlar. Loose: grup dışında kaldığı için listeye girmeyen nesneler (yazılar hariç).</summary>
public sealed record Drawing(List<DrawnGroup> Groups, int Loose, int Hidden, bool ScaleIsOne)
{
    public List<DrawnNote> Notes { get; init; } = new();
    /// <summary>İstenmişse dosyanın genel görünümü.</summary>
    public Overview? View { get; init; }
}

public sealed record DrawingFile(string Path, string Name, DateTime Modified);

public interface IDrawingSource : IDisposable
{
    List<DrawingFile> List(string folder);
    /// <summary>Listede gösterilecek küçük resim; dosya açılmadan, hızlıca. Yoksa null.</summary>
    (byte[] Image, string Type)? Preview(string path);
    /// <summary>Kullanıcı istemeden dosya açılabilir mi? Tasarımcı CorelDRAW'da çalışırken araya girilmez.</summary>
    bool Free { get; }
    /// <summary>Dosyadaki bütün işlerin, yazılarıyla birlikte tek resmi. stop doğru olunca yarıda bırakır (OperationCanceledException).</summary>
    /// <param name="step">Geçilen yer ve bir sonraki bilinen yer, 0-1.</param>
    Overview Shoot(string path, IReadOnlyList<Notes.Name> names, Func<bool> stop, Action<double, double> step);
    /// <summary>Uzun sürer; her resimden sonra (biten, toplam) bildirir. Özgün dosyaya asla yazmaz.</summary>
    /// <param name="view">Dosyanın genel görünümü de alınsın.</param>
    Drawing Read(string path, Action<int, int> progress, IReadOnlyList<Notes.Name> names, bool view = false);
    /// <summary>
    /// Grupları istenen çözünürlükte 1:1 CMYK TIFF olarak <paramref name="temp"/> içine verir; her biri hazır olunca bildirir.
    /// Dosya bildirimden sonra silinir.
    /// </summary>
    void Export(string path, IReadOnlyList<(DrawnGroup Group, int Dpi)> wanted, string temp, IReadOnlyList<Notes.Name> names, Action<int, string> ready);
}

/// <summary>Aynı ölçüde ve aynı görünen gruplar: operatöre bir kez sorulur.</summary>
public sealed record PrintJob(string Id, double WidthCm, double HeightCm, byte[] Image, string ImageType, List<DrawnGroup> Groups, Reading Reading, int Quantity)
{
    /// <summary>Birlikte açılan dosyaların kaçıncısından geldiği.</summary>
    public int File { get; init; }
    /// <summary>Notları işlere dağıtır; ikinci değer, işi bulunamayan notlardır.</summary>
    public static (List<PrintJob> Jobs, List<string> Orphans) Read(Drawing d, IReadOnlyList<Notes.Name> names)
    {
        var main = d.Groups.Where(g => !g.Leftover).ToList();
        var r = Notes.Read(main.Select(g => (g.Page, g.Box)).ToList(), d.Notes, names, main.Select(g => g.PhotoOnly).ToList());
        var readings = main.Zip(r.Readings, (g, x) => g.Doubt == null ? x : x with { Problem = x.Problem == null ? g.Doubt : g.Doubt + " " + x.Problem }).ToList();
        var rest = d.Groups.Where(g => g.Leftover).ToList();
        readings.AddRange(rest.Select(_ => Reading.None with { Material = Cli.InputFiles.NotPrinted }));
        return (From(d with { Groups = main.Concat(rest).ToList() }, readings), r.Orphans);
    }

    /// <summary>Notu farklı olan aynı görünümlü gruplar birleşmez: biri folyo, biri branda olabilir.</summary>
    public static List<PrintJob> From(Drawing d, IReadOnlyList<Reading> readings) => d.Groups.Zip(readings, (First, Second) => (First, Second))
        .GroupBy(g => (Math.Round(g.First.WidthCm, 2), Math.Round(g.First.HeightCm, 2), Sistem.Sha256Hex(g.First.Image), g.Second.Material, g.Second.Problem, g.First.Leftover))
        .Select((g, i) =>
        {
            var (f, r) = g.First();
            if (r.Text.Length == 0 && g.All(x => x.First.PhotoOnly)) r = r with { Material = Cli.InputFiles.NotPrinted };
            string All(Func<Reading, string> part) => string.Join(" / ", g.Select(x => part(x.Second)).Where(t => t.Length > 0).Distinct());
            return new PrintJob("i" + (i + 1), f.WidthCm, f.HeightCm, f.Image, f.ImageType, g.Select(x => x.First).ToList(), r with { Text = All(x => x.Text), Own = All(x => x.Own), Shared = All(x => x.Shared) }, g.Sum(x => x.Second.Quantity));
        }).ToList();
}

/// <summary>--deneme: CorelDRAW olmadan ekranı göstermek için uydurma işler.</summary>
public sealed class DemoSource : IDrawingSource
{
    // Son sütun: parçanın üstündeki not. Sıra, sahadaki bir dosyanın düzenini örnek alır.
    private static readonly (string T, double W, double H, int N, string C, string? Note)[] Jobs =
    {
        ("MONTAJ FOTOĞRAFI", 62, 35, 1, "#6d7c86", null), ("TENTE", 350, 35, 1, "#1f3a5f", "TENTE PEÇESİ / AVRUPA BRANDA BASKI"),
        ("MENÜ", 200, 70, 1, "#9b2c2c", "1 ADET 200X70CM BRANDA + KUŞGÖZÜ"), ("LİSTE", 50, 92, 1, "#7c3f58", "2 ADET FOLYO BASKI"),
        ("WC", 20, 8, 8, "#46525e", "8 ADET FOLYO"), ("İTİNİZ", 47, 68, 1, "#3c6e71", "3 ADET KUMLAMA"),
        ("VİTRİN", 120, 90, 1, "#3f6b4f", "ONE WAY 140X90"), ("BÜYÜK CEPHE", 400, 250, 1, "#b86b34", null)
    };
    // Tek başlık altında farklı ölçülerde parçalar; adedi olanın adedi üstünde yazar.
    private static readonly (string T, double W, double H, int N, string C, string? Note)[] Market =
    {
        ("KASAP", 60, 90, 1, "#9b2c2c", null), ("MANAV", 45, 45, 1, "#3f6b4f", "5 ADET"), ("KASA", 70, 30, 1, "#1f3a5f", null), ("İNDİRİM", 50, 70, 1, "#b86b34", "12 ADET"), ("SÜT", 30, 80, 1, "#46525e", null), ("AÇIK", 40, 20, 1, "#3c6e71", "2 ADET")
    };
    private static readonly (string T, double W, double H, int N, string C, string? Note)[] Signs =
    {
        ("BARET TAK", 70, 50, 1, "#1f3a5f", "10 ADET"), ("DİKKAT", 70, 50, 1, "#b86b34", "8 ADET"), ("SİGARA İÇME", 70, 50, 1, "#9b2c2c", "7 ADET"), ("ÇIKIŞ", 70, 50, 1, "#3f6b4f", "5 ADET")
    };

    public List<DrawingFile> List(string folder) => new()
    {
        new("deneme/Köşe Büfe.cdr", "Köşe Büfe", DateTime.Today), new("deneme/Yıldız Market.cdr", "Yıldız Market - FOLYO BASKI", DateTime.Today.AddDays(-1)),
        new("deneme/Levha.cdr", "Örnek İnşaat - İSG LEVHALARI 70X50 - 31 ADET", DateTime.Today.AddDays(-2))
    };

    public (byte[] Image, string Type)? Preview(string path) => (Encoding.UTF8.GetBytes(
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 96 72\"><rect width=\"96\" height=\"72\" fill=\"#fff\"/><rect x=\"6\" y=\"8\" width=\"84\" height=\"22\" fill=\"{(path.Contains("Köşe") ? "#9b2c2c" : "#1f3a5f")}\"/><rect x=\"6\" y=\"36\" width=\"38\" height=\"28\" fill=\"#3f6b4f\"/><rect x=\"50\" y=\"36\" width=\"40\" height=\"28\" fill=\"#b86b34\"/></svg>"), "image/svg+xml");

    public bool Free => true;

    public Overview Shoot(string path, IReadOnlyList<Notes.Name> names, Func<bool> stop, Action<double, double> step)
    {
        var d = Read(path, (a, b) => { if (stop()) throw new OperationCanceledException(); step((double)a / Math.Max(1, b), (a + 1d) / Math.Max(1, b)); Thread.Sleep(b > 0 ? 1800 / b : 0); }, names); // gerçek dosya gibi birkaç saniye sürsün
        return Whole(d);
    }

    private static Overview Whole(Drawing d)
    {
        var all = Pieces.Union(d.Groups.Select(g => g.Box).Concat(d.Notes.Select(n => n.Box)));
        var b = new StringBuilder(FormattableString.Invariant($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{all.X - 10} {-all.Top - 10} {all.W + 20} {all.H + 20}\" width=\"1800\"><rect x=\"{all.X - 10}\" y=\"{-all.Top - 10}\" width=\"100%\" height=\"100%\" fill=\"#fff\"/>"));
        foreach (var g in d.Groups)
        {
            string inner = Encoding.UTF8.GetString(g.Image);
            int view = inner.IndexOf("viewBox"), end = inner.IndexOf('"', view + 9);
            b.Append(FormattableString.Invariant($"<svg x=\"{g.Box.X}\" y=\"{-g.Box.Top}\" width=\"{g.Box.W}\" height=\"{g.Box.H}\" {inner.Substring(view, end - view + 1)}")).Append(inner.Substring(inner.IndexOf('>')));
        }
        foreach (var n in d.Notes) b.Append(FormattableString.Invariant($"<text x=\"{n.Box.X}\" y=\"{-n.Box.Y}\" font-family=\"sans-serif\" font-weight=\"700\" font-size=\"{n.Box.H}\">{n.Text}</text>"));
        var image = Encoding.UTF8.GetBytes(b.Append("</svg>").ToString());
        return new Overview(image, new() { image }, "image/svg+xml") { Notes = Overview.InOrder(d.Notes), Areas = new() { new(1, all.X - 10, all.Y - 10, all.W + 20, all.H + 20) } };
    }

    public Drawing Read(string path, Action<int, int> progress, IReadOnlyList<Notes.Name> names, bool view = false)
    {
        var groups = new List<DrawnGroup>();
        var notes = new List<DrawnNote>();
        bool first = path.Contains("Köşe");
        var list = first ? Jobs : path.Contains("Levha") ? Signs : Market;
        if (!first) notes.Add(new DrawnNote(1, new Box(0, 12, 90, 14), list == Signs ? "5 MM DEKOTA ÜZERİ FOLYO BASKI" : "FOLYO BASKI") { Eye = list == Signs ? 1 : null });
        int total = list.Sum(j => j.N);
        double x = 0;
        foreach (var (t, w, h, n, c, note) in list)
        {
            double y = first ? 0 : -h;
            if (note != null) notes.Add(new DrawnNote(1, new Box(x, y + h + 2, n * (w + 2) - 2, 5), note));
            for (int i = 0; i < n; i++, x += w + 2)
            {
                Thread.Sleep(40);
                double size = Math.Min(h * 0.6, w * 0.86 / (t.Length * 0.8));
                string svg = FormattableString.Invariant($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {w} {h}\" width=\"{w * 4}\" height=\"{h * 4}\"><rect width=\"100%\" height=\"100%\" fill=\"{c}\"/><text x=\"50%\" y=\"50%\" fill=\"#fff\" font-family=\"sans-serif\" font-weight=\"700\" font-size=\"{size}\" text-anchor=\"middle\" dominant-baseline=\"central\">{t}</text></svg>");
                groups.Add(new DrawnGroup($"S1 Grup {groups.Count + 1:00}", w, h, Encoding.UTF8.GetBytes(svg), "image/svg+xml") { Order = groups.Count, Box = new Box(x, y, w, h), PhotoOnly = first && note == null && w < 100 });
                progress(groups.Count, total);
            }
            x += 20;
        }
        // Üstünde baskı yazısı olmayan, gruplanmamış bir resim.
        if (list == Market) groups.Add(new DrawnGroup("S1 Resim", 62, 35, Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 62 35\"><rect width=\"100%\" height=\"100%\" fill=\"#6d7c86\"/><circle cx=\"31\" cy=\"17\" r=\"9\" fill=\"#fff\"/></svg>"), "image/svg+xml") { Order = groups.Count, Box = new Box(0, -300, 62, 35), PhotoOnly = true, Leftover = true });
        var all = new Drawing(groups, 3, 0, true) { Notes = notes };
        return view ? all with { View = Whole(all) } : all;
    }

    /// <summary>Düz renk zemin ve sol üst köşede beyaz bir kare: yön ve bölme gözle denetlenebilsin.</summary>
    public void Export(string path, IReadOnlyList<(DrawnGroup Group, int Dpi)> wanted, string temp, IReadOnlyList<Notes.Name> names, Action<int, string> ready)
    {
        for (int i = 0; i < wanted.Count; i++)
        {
            var (g, dpi) = wanted[i];
            string color = Encoding.UTF8.GetString(g.Image).Split("fill=\"#")[1][..6], file = Path.Combine(temp, i + ".tif");
            var rgb = Sistem.FromHex(color);
            int w = PrintFile.Pixels(Units.FromCm(g.WidthCm), dpi), h = PrintFile.Pixels(Units.FromCm(g.HeightCm), dpi), corner = Math.Min(w, h) / 4;
            using (var t = new TiffWriter(file, w, h, dpi, null))
                for (int y = 0; y < h; y += TiffWriter.StripRows)
                {
                    int rows = Math.Min(TiffWriter.StripRows, h - y);
                    var b = new byte[w * 4 * rows];
                    for (int r = 0; r < rows; r++)
                        for (int x = y + r < corner ? corner : 0; x < w; x++)
                            for (int c = 0; c < 3; c++) b[(r * w + x) * 4 + c] = (byte)(255 - rgb[c]);
                    t.Write(b, rows);
                    if (y + rows == h) t.Finish();
                }
            ready(i, file);
            File.Delete(file);
        }
    }

    public void Dispose() { }
}
