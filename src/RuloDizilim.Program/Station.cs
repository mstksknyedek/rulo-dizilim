using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using RuloDizilim.Cli;

namespace RuloDizilim.Program;

/// <summary>Tek kullanıcılık iş akışı: dosya aç, malzemeleri al, diz, kaydet.</summary>
public sealed class Station : IDisposable
{
    public const string Unknown = "?";
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IDrawingSource source;
    private readonly string outputDir;
    private readonly TimeSpan patience;
    private readonly BlockingCollection<Action> work = new();
    private readonly Thread thread;
    private readonly object gate = new();
    private readonly Dictionary<string, DrawingFile> files = new();
    private readonly List<string> order = new(); // ekrandaki sırası

    private string state = "bos", error = "";
    private int done, total, run;
    private bool busy, cancel; // baskı dosyası hazırlanıyor; kullanıcı vazgeçti
    private int loading;       // açılmakta olan (vazgeçilmiş olsa da bitmemiş) dosyalar
    private string printState = "", printError = ""; // "", yapiliyor, tamam, hata
    private double printed;
    private List<object> printFiles = new();
    private DateTime lastProgress;
    private readonly History history;
    private List<DrawingFile> chosen = new();                       // seçilen dosyalar
    private List<Loaded> open = new();                              // açılabilenler
    private List<(string Name, string Error)> failed = new();
    private int at;                                                 // kaçıncı dosya açılıyor
    private readonly Dictionary<string, Loaded> kept = new();       // yeniden seçilince CorelDRAW'da açılmasın
    private List<PrintJob> jobs = new();
    // Genel görünümler: kullanıcının işi yokken, ekranda görünen dosyalar için sırayla alınır.
    private readonly Shots shots;
    private readonly List<(string Key, DrawingFile File, bool Asked)> shotQueue = new();
    private readonly HashSet<string> shotFailed = new();
    private string shotNow = "";
    private bool shooting, closing;
    // CorelDRAW başında biri var: sıradakiler bekler, arada bir yeniden bakılır.
    private bool away;
    private (double At, double Next, DateTime Since) step;

    /// <summary>Okunmuş bir tasarım. Kimlikleri dosyaya özeldir; birlikte açılınca başına dosya sırası gelir.</summary>
    private sealed record Loaded(DrawingFile File, DateTime Stamp, IReadOnlyList<Notes.Name> Names, Drawing Drawing, List<PrintJob> Jobs, List<string> Orphans);

    public Settings Settings { get; }
    public string? LastReport { get; private set; }
    public string? LastFolder { get; private set; }
    public bool Busy { get { lock (gate) return busy || loading > 0; } }

    public Station(IDrawingSource source, Settings settings, string outputDir, TimeSpan? patience = null)
    {
        this.source = source; Settings = settings; this.outputDir = outputDir;
        history = new History(Path.Combine(settings.Dir, "gecmis.json"), outputDir,
            name => settings.Materials.Where(m => Ascii(m.Name) == name).Select(m => ((string, string)?)(m.Id, m.Name)).FirstOrDefault());
        shots = new Shots(Path.Combine(settings.Dir, "gorunum2"));
        foreach (string old in new[] { "onizleme", "gorunum" }) // eski sürümlerin küçük boy resimleri
            try { string d = Path.Combine(settings.Dir, old); if (Directory.Exists(d)) Directory.Delete(d, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        this.patience = patience ?? TimeSpan.FromSeconds(150);
        // CorelDRAW nesneleri yalnızca onları oluşturan STA iş parçacığından kullanılır.
        thread = new Thread(Run) { IsBackground = true, Name = "CorelDRAW" };
        if (Sistem.Windows) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>İşleri sırayla yapar. Boş kaldığında, CorelDRAW'ın başındaki kişi çekildi mi diye yeniden bakar.</summary>
    private void Run()
    {
        while (!work.IsCompleted)
        {
            if (work.TryTake(out var a, 1500)) a();
            else lock (gate) if (away) { away = false; Pump(); }
        }
    }

    public object Files()
    {
        var list = source.List(Settings.Folder);
        var past = history.All;
        lock (gate)
        {
            files.Clear(); order.Clear();
            return list.Select(f =>
            {
                string id = IdOf(f);
                files[id] = f; order.Add(id);
                var p = History.Find(past, f);
                return new { id, ad = f.Name, zaman = When(f.Modified), surum = f.Modified.Ticks.ToString(CultureInfo.InvariantCulture), basim = p == null ? null : When(p.Value.Entry.Zaman), degisti = p?.Changed == true, resim = shots.Pages(Shots.KeyOf(f)) };
            }).ToList();
        }
    }

    private static string IdOf(DrawingFile f) => Sistem.Sha256Hex(Encoding.UTF8.GetBytes(f.Path))[..16];

    private static string When(DateTime t)
    {
        int days = (DateTime.Today - t.Date).Days;
        return (days <= 0 ? "Bugün" : days == 1 ? "Dün" : t.ToString(t.Year == DateTime.Today.Year ? "d MMMM" : "d MMMM yyyy", Tr)) + t.ToString(" HH:mm", Tr);
    }

    /// <summary>Baskı dosyası alınmış son işler ve bugünün malzeme toplamı.</summary>
    public object Past()
    {
        var all = history.All;
        object Sum(IEnumerable<History.Entry> list, bool byRoll) => list.SelectMany(e => e.Dosyalar).GroupBy(d => (d.Kod, d.Malzeme, En: byRoll ? d.En : 0))
            .Select(g => new { kod = g.Key.Kod, ad = g.Key.Malzeme, en = g.Key.En, metre = Math.Round(g.Sum(d => d.Metre), 2) }).ToList();
        // Aynı iş gün içinde yeniden hazırlandıysa yalnızca sonuncusu sayılır.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var today = all.Where(e => e.Zaman.Date == DateTime.Today).Where(e => e.Designs.Count(d => seen.Add(d.Key)) > 0).ToList();
        return new
        {
            bugunIs = seen.Count, bugun = Sum(today, false),
            isler = all.Take(60).Select(e => new { id = e.Id, ad = e.Ad, isler = e.Birlikte?.Select(d => d.Ad).ToList(), zaman = When(e.Zaman), dosya = e.Dosyalar.Count, var = Directory.Exists(e.Klasor), malzemeler = Sum(new[] { e }, true) }).ToList()
        };
    }

    public string? PastFolder(string id) => history.All.FirstOrDefault(e => e.Id == id)?.Klasor;

    public (byte[] Image, string Type)? Preview(string id)
    {
        DrawingFile? f; lock (gate) files.TryGetValue(id, out f);
        if (f == null) return null;
        if (Shot(id, 0) is { } own) return own;
        Want(id, false);
        return source.Preview(f.Path);
    }

    /// <summary>Dosyanın CorelDRAW'dan alınmış genel görünümü. 0: küçük resim, 1..: sayfalar.</summary>
    public (byte[] Image, string Type)? Shot(string id, int page)
    {
        DrawingFile? f; lock (gate) files.TryGetValue(id, out f);
        return f == null || shots.Pages(Shots.KeyOf(f)) == 0 ? null : shots.Get(Shots.KeyOf(f), page);
    }

    /// <summary>Listedeki her dosya için: kaç sayfa resmi var, sırada mı, alınamadı mı.</summary>
    public object Shooting()
    {
        var names = Settings.NoteNames;
        lock (gate) return files.ToDictionary(f => f.Key, f =>
        {
            string key = Shots.KeyOf(f.Value);
            int n = shots.Pages(key);
            var texts = shots.Notes(key);
            var (materials, after) = Notes.Summary(texts, names);
            bool waits = n == 0 && (shotNow == key || shotQueue.Any(q => q.Key == key));
            return new { yuzde = waits && shotNow == key ? Percent() : (int?)null, mesgul = waits && away, yazilar = texts.Select(t => Said(t, names)).OrderByDescending(t => t.Baski).Select(t => new { yazi = t.Text, baski = t.Baski, ek = t.After }).ToList(),
                malzeme = materials.Select(m => Settings.Materials.FirstOrDefault(r => r.Id == m)?.Name ?? m).ToList(), ek = after, sayfa = n, durum = n > 0 ? "hazir" : waits ? "bekliyor" : "yok" };
        });
    }

    private static (string Text, bool Baski, List<string> After) Said(string t, IReadOnlyList<Notes.Name> names) => Notes.IsNote(t, names) ? (t, true, Notes.After(t)) : (t, false, new());

    /// <summary>CorelDRAW bir adımın ortasında haber vermez; o sırada yüzde, sonraki adıma varmadan yavaşlayarak ilerler.</summary>
    private int Percent() => Math.Min(99, (int)(100 * (step.At + (step.Next - step.At) * 0.9 * (1 - Math.Exp(-(DateTime.UtcNow - step.Since).TotalSeconds / 6)))));

    private const int Ahead = 60;
    /// <summary>Program açılınca klasördeki işlerin resimleri, ekrandaki sırayla, kimse basmadan alınır.</summary>
    public void WantAll()
    {
        List<string> ids; lock (gate) ids = order.Take(Ahead).ToList();
        foreach (string id in ids) Want(id, false);
    }

    /// <param name="asked">Kullanıcı resme bastı: daha önce alınamamış olsa da ve CorelDRAW açık olsa da denenir.</param>
    public void Want(string id, bool asked)
    {
        lock (gate)
        {
            if (!files.TryGetValue(id, out var f)) return;
            string key = Shots.KeyOf(f);
            if (shots.Pages(key) > 0 || shotNow == key) return;
            if (!asked && (shotQueue.Any(q => q.Key == key) || shotFailed.Contains(key) || shots.Failed(key))) return;
            shotQueue.RemoveAll(q => q.Key == key);
            shotQueue.Insert(asked ? 0 : shotQueue.Count, (key, f, asked));
            Pump();
        }
    }

    /// <summary>Kilit altında çağrılır. Her resim ayrı iştir; araya giren dosya açma ya da baskı öne geçer.</summary>
    private void Pump()
    {
        if (shooting || closing || busy || loading > 0 || shotQueue.Count == 0 || (away && !shotQueue[0].Asked)) return;
        shooting = true;
        work.Add(Shoot);
    }

    private void Shoot()
    {
        bool Stop() { lock (gate) return closing || busy || loading > 0; }
        string key = "";
        DrawingFile? file = null;
        bool marked = false, asked = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Unmark() { try { if (marked) shots.End(key); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        try
        {
            if (Stop()) return;
            bool free = source.Free;
            lock (gate)
            {
                if (shotQueue.Count == 0) return;
                // Tasarımcı o anda CorelDRAW'da çalışıyorsa araya girilmez; başka pencereye geçince sürer. Resme basılırsa hemen alınır.
                if (!free && !shotQueue[0].Asked) { away = true; return; }
                step = (0, 0.03, DateTime.UtcNow);
                (key, file, asked) = shotQueue[0]; shotQueue.RemoveAt(0); shotNow = key;
            }
            shots.Begin(key); marked = true;
            var o = source.Shoot(file.Path, Settings.NoteNames, Stop, (a, b) => { lock (gate) step = (a, b, DateTime.UtcNow); });
            shots.Save(key, o);
            shots.End(key);
            Log.Write(Sistem.Tr($"Önizleme alındı: {file.Name}, {o.Pages.Count} sayfa, {watch.Elapsed.TotalSeconds:0.0} sn"));
        }
        catch (OperationCanceledException)
        {
            Unmark();
            if (file != null) lock (gate) shotQueue.Insert(0, (key, file, asked));
        }
        catch (Exception e)
        {
            Log.Write($"Önizleme alınamadı: {file?.Name}: {e.Message}");
            // CorelDRAW'u kilitleyen dosya işaretli kalır; başka bir hatada program yeniden açılınca bir daha denenir.
            if (watch.Elapsed < TimeSpan.FromSeconds(100)) Unmark();
            lock (gate) shotFailed.Add(key);
        }
        finally { lock (gate) { shotNow = ""; shooting = false; Pump(); } }
    }

    public bool Printing { get { lock (gate) return printState == "yapiliyor"; } }

    public string? Open(string id) => Open(new[] { id });

    /// <summary>Bir ya da birkaç dosyayı sırayla açar; hepsinin işleri tek listede toplanır.</summary>
    public string? Open(IReadOnlyList<string> ids)
    {
        lock (gate)
        {
            if (busy) return "Baskı dosyası hazırlanıyor. Biraz bekle.";
            // Vazgeçilen dosya ilk fırsatta durur, yenisi sıraya girer; cevap vermeyen CorelDRAW'a yeni iş verilmez.
            if (loading > 0 && state != "bos") return "Önceki dosya hâlâ açılıyor. Biraz bekle.";
            if (ids.Count == 0) return "Önce bir iş seç.";
            var list = new List<DrawingFile>();
            foreach (string id in ids.Distinct())
            {
                if (!files.TryGetValue(id, out var f)) return ids.Count == 1 ? "Bu dosya artık yerinde değil." : "Seçilen işlerden biri artık yerinde değil. Listeden yeniden seç.";
                list.Add(f);
            }
            chosen = list; open = new(); failed = new(); jobs = new(); at = 0; LastReport = null; printState = "";
            state = "aciliyor"; error = ""; done = total = 0; lastProgress = DateTime.UtcNow;
            int mine = ++run;
            // Geri dönüp aynı işe girince, dosya değişmediyse CorelDRAW'da yeniden açılmaz.
            var names = Settings.NoteNames;
            if (list.All(f => Kept(f, names) != null)) { open = list.Select(f => Kept(f, names)!).ToList(); Ready(); return null; }
            loading++;
            work.Add(() => Load(list, names, mine));
            return null;
        }
    }

    private Loaded? Kept(DrawingFile f, IReadOnlyList<Notes.Name> names) =>
        kept.TryGetValue(f.Path, out var l) && File.GetLastWriteTimeUtc(f.Path) == l.Stamp && l.Names.SequenceEqual(names) ? l with { File = f } : null;

    /// <summary>Kilit altında çağrılır.</summary>
    private void Ready()
    {
        jobs = open.SelectMany((l, k) => l.Jobs.Select(j => j with { Id = k == 0 ? j.Id : $"d{k + 1}{j.Id}", File = k })).ToList();
        if (open.Count == 0) (state, error) = ("hata", failed.Count == 1 ? failed[0].Error : string.Join(" ", failed.Select(f => $"{f.Name}: {f.Error}")));
        else state = "hazir";
    }

    /// <summary>Geri düğmesi: dosya açılıyorsa ya da baskı dosyası hazırlanıyorsa yarıda bırakılır.</summary>
    public void Cancel()
    {
        lock (gate)
        {
            if (printState == "yapiliyor") cancel = true;
            else if (state == "aciliyor") { run++; state = "bos"; }
        }
    }

    private void Load(List<DrawingFile> list, List<Notes.Name> names, int mine)
    {
        try
        {
            foreach (var f in list)
            {
                Loaded? l;
                lock (gate)
                {
                    if (mine != run) throw new OperationCanceledException();
                    done = total = 0; lastProgress = DateTime.UtcNow;
                    l = Kept(f, names);
                }
                string? wrong = null;
                if (l == null)
                    try { l = Read(f, names, mine); if (l.Jobs.Count == 0) wrong = $"Dosyada basılacak bir şey bulunamadı. Listeye girmeyen {l.Drawing.Loose} küçük nesne var."; }
                    catch (Exception e) when (e is not OperationCanceledException) { Log.Write("HATA " + e); wrong = e.Message; }
                lock (gate)
                {
                    if (mine != run || state != "aciliyor") return; // beklemekten vazgeçilmiş
                    at++;
                    // Biri açılamadıysa ötekiler beklemez; hangisinin eksik olduğu ekranda yazar.
                    if (wrong != null) { failed.Add((f.Name, wrong)); continue; }
                    if (kept.Count >= 40) kept.Clear();
                    kept[f.Path] = l!;
                    open.Add(l!);
                }
            }
            lock (gate) if (mine == run && state == "aciliyor") Ready();
        }
        catch (OperationCanceledException) { Log.Write("Açılmasından vazgeçildi."); }
        finally { lock (gate) { loading--; Pump(); } }
    }

    private Loaded Read(DrawingFile f, List<Notes.Name> names, int mine)
    {
        Log.Write("Açılıyor: " + f.Path);
        var time = File.GetLastWriteTimeUtc(f.Path);
        var d = source.Read(f.Path, (a, b) => { lock (gate) { if (mine != run) throw new OperationCanceledException(); done = a; total = b; lastProgress = DateTime.UtcNow; } }, names, shots.Pages(Shots.KeyOf(f)) == 0);
        if (d.View != null)
            try { shots.Save(Shots.KeyOf(f), d.View); d = d with { View = null }; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Genel görünüm saklanamadı: " + e.Message); }
        var (list, orphans) = PrintJob.Read(d, names);
        Log.Write($"Açıldı: {d.Groups.Count} parça, {list.Count} farklı iş, listeye girmeyen {d.Loose}, gizli {d.Hidden}, yazı {d.Notes.Count}, notu okunan {list.Count(j => j.Reading.Text.Length > 0)}, işi bulunamayan not {orphans.Count}");
        foreach (var g in d.Groups) Log.Write(Sistem.Tr($"  {(g.Leftover ? "artan" : "iş")} s{g.Page} {g.Name} ({g.Box.X:0.#}; {g.Box.Y:0.#}; {g.Box.W:0.#}×{g.Box.H:0.#}) {g.Doubt}"));
        foreach (var n in d.Notes) Log.Write(Sistem.Tr($"  yazı s{n.Page} ({n.Box.X:0.#}; {n.Box.Y:0.#}; {n.Box.W:0.#}×{n.Box.H:0.#}): {n.Text}"));
        foreach (var j in list) Log.Write(Sistem.Tr($"  okundu {j.Id}: {j.WidthCm:0.#}×{j.HeightCm:0.#}, {j.Reading.Material ?? "?"}, {j.Quantity} adet, {j.Reading.Text} {j.Reading.Problem}"));
        return new Loaded(f, time, names, d, list, orphans);
    }

    /// <summary>Ekrandaki cevaplar bu anahtarla saklanır; tasarım ya da programın onu okuyuşu değişirse eski cevaplar başka işe kaymaz.</summary>
    private static string KeyOf(Loaded l) => Sistem.Sha256Hex(Encoding.UTF8.GetBytes(l.File.Path + "|" + l.File.Modified.Ticks + string.Concat(l.Jobs.Select(j =>
        FormattableString.Invariant($"|{j.WidthCm}x{j.HeightCm};{j.Quantity};{j.Reading.Material};{j.Reading.Text};{j.Groups[0].Box.X:0.#};{j.Groups[0].Box.Y:0.#}")))))[..24];

    public object Status()
    {
        lock (gate)
        {
            if (state == "aciliyor" && DateTime.UtcNow - lastProgress > patience)
            {
                state = "hata";
                error = "CorelDRAW cevap vermiyor. Arkada açık kalmış bir CorelDRAW penceresi olabilir.";
                Log.Write("HATA zaman aşımı, " + done + "/" + total);
            }
            if (printState == "yapiliyor" && DateTime.UtcNow - lastProgress > TimeSpan.FromMinutes(30))
            {
                (printState, printError) = ("hata", "CorelDRAW yarım saattir cevap vermiyor.");
                Log.Write("HATA baskı dosyası zaman aşımı");
            }
            var known = Settings.Materials.Select(m => m.Id).Append(InputFiles.NotPrinted).ToHashSet();
            return new
            {
                baski = new { durum = printState, hata = printError, yuzde = printed * 100, dosyalar = printFiles },
                uyarilar = open.SelectMany(l => l.Orphans).ToList(), durum = state, hata = error, biten = done, toplam = total,
                dosya = at < chosen.Count ? chosen[at].Name : chosen.LastOrDefault()?.Name, sira = at + 1, kac = chosen.Count,
                acilmayan = failed.Select(f => new { ad = f.Name, hata = f.Error }).ToList(),
                dosyalar = state != "hazir" ? null : open.Select(l =>
                {
                    var (material, count) = Notes.FromFileName(l.File.Name, l.Names);
                    return new { id = IdOf(l.File), surum = l.File.Modified.Ticks.ToString(CultureInfo.InvariantCulture), ad = l.File.Name, anahtar = KeyOf(l), malzeme = material != null && known.Contains(material) ? material : null, adet = count,
                        yazilar = Overview.InOrder(l.Drawing.Notes).Where(t => Notes.IsNote(t, l.Names)).ToList() };
                }).ToList(),
                isler = state == "hazir" ? jobs.Select(j => new
                {
                    id = j.Id, dosya = j.File, en = j.WidthCm, boy = j.HeightCm, adet = j.Quantity, adetli = j.Reading.Counted, goz = j.Reading.ByEye, yer = Place(j), not = j.Reading.Text, kendi = j.Reading.Own, ortak = j.Reading.Shared, ek = Notes.After(j.Reading.Text), sorun = j.Reading.Problem,
                    ipucu = j.Reading.Problem != null && j.Reading.Material is { } hint && known.Contains(hint) ? hint : null,
                    oneri = j.Reading.Problem == null && j.Reading.Material is { } m && known.Contains(m) ? m : null
                }).ToList() : null
            };
        }
    }

    /// <summary>İşin, üstündeki yazılarla birlikte sayfa resmindeki yeri; değerler resmin enine ve boyuna orandır. Resim yoksa null.</summary>
    private object? Place(PrintJob j)
    {
        var g = j.Groups[0];
        var areas = shots.Areas(Shots.KeyOf(open[j.File].File));
        int k = areas.FindIndex(a => a.Page == g.Page);
        if (k < 0 || g.Box.W <= 0 || g.Box.H <= 0) return null;
        var p = areas[k];
        double side = Math.Max(g.Box.W * 0.06, g.Box.H * 0.06), up = Math.Max(g.Box.H, g.Box.W * 0.4);
        // Hiçbir not okunamadıysa üstünde ne varsa görünsün; yalnız ortak başlığı varsa yarım başlık görünmesin.
        double top = j.Reading.Top is { } t && t > g.Box.Top ? Math.Min(t, g.Box.Top + 1.2 * up) : j.Reading.Text.Length > 0 ? g.Box.Top : g.Box.Top + 0.6 * up;
        double x0 = Math.Max(p.X, g.Box.X - side), x1 = Math.Min(p.X + p.W, g.Box.Right + side), y0 = Math.Max(p.Y, g.Box.Y - side), y1 = Math.Min(p.Y + p.H, top + side);
        return x1 <= x0 || y1 <= y0 ? null : new { sayfa = k + 1, x = (x0 - p.X) / p.W, y = (p.Y + p.H - y1) / p.H, w = (x1 - x0) / p.W, h = (y1 - y0) / p.H, oran = p.W / p.H };
    }

    public PrintJob? Find(string id) { lock (gate) return jobs.FirstOrDefault(j => j.Id == id); }

    /// <summary>Cevaplar: iş kimliği → malzeme kodu, "-" (basılmayacak) ya da "?" (bilmiyorum). dpis: malzeme kodu → bu baskının dpi değeri; yoksa ayardaki. gaps: malzeme kodu → işler arası boşluk, cm; 0 dip dibe. widths: malzeme kodu → elde olan rulonun eni, cm; yoksa program seçer.</summary>
    public object Arrange(Dictionary<string, string> answers, bool save, Dictionary<string, int>? quantities = null, Dictionary<string, int>? dpis = null, Dictionary<string, double>? gaps = null, Dictionary<string, double>? widths = null)
    {
        List<PrintJob> all; List<Loaded> from; List<string> missing;
        lock (gate)
        {
            if (state != "hazir") return Fail("Önce bir iş seç.");
            if (save && busy) return Fail("Baskı dosyası zaten hazırlanıyor. Biraz bekle.");
            all = jobs; from = open; missing = failed.Select(f => f.Name).ToList();
        }
        if (dpis?.Values.Any(v => v is < Settings.MinDpi or > Settings.MaxDpi) == true) return Fail($"Dpi {Settings.MinDpi} ile {Settings.MaxDpi} arasında olmalı.");
        if (gaps?.Values.Any(v => !(v >= 0 && v <= 10)) == true) return Fail("İşler arası boşluk 0 ile 10 cm arasında olmalı.");
        var rules = Settings.Materials.Select(m => gaps != null && gaps.TryGetValue(m.Id, out double g) ? m.WithGap(g) : m).ToList();
        var ask = new List<string>();
        var list = new List<Job>();
        var csv = new StringBuilder("ad;malzeme;en;boy;adet;dondurme;yon\r\n");
        // Birkaç firma aynı ruloda: her parçanın adı, firmanın harfiyle başlar.
        string Tag(PrintJob j) => from.Count > 1 ? Letter(j.File) + " · " : "";
        foreach (var j in all)
        {
            answers.TryGetValue(j.Id, out string? a);
            var rule = rules.FirstOrDefault(r => r.Id == a);
            if (rule == null && a != InputFiles.NotPrinted) { ask.Add(j.Id); continue; }
            int quantity = quantities != null && quantities.TryGetValue(j.Id, out int q) ? q : j.Quantity;
            if (quantity is < 1 or > 9999) return Fail("Adet 1 ile 9999 arasında olmalı.");
            foreach (var g in quantity == j.Groups.Count ? j.Groups : j.Groups.Take(1))
                csv.Append(Sistem.Tr($"{(from.Count > 1 ? from[j.File].File.Name.Replace(';', ',') + ": " : "")}{g.Name};{rule?.Name ?? InputFiles.NotPrinted};{g.WidthCm:0.00};{g.HeightCm:0.00};{(quantity == j.Groups.Count ? 1 : quantity)};;\r\n"));
            if (rule != null)
                list.Add(new Job { Id = j.Id, Name = Tag(j) + j.Groups[0].Name, MaterialId = rule.Id, WidthCm = j.WidthCm, HeightCm = j.HeightCm, Quantity = quantity });
        }
        // Malzemesi belli olmayan iş varken dizilim gösterilir ama kaydedilmez.
        if (save && ask.Count > 0) return Fail("Malzemesi belli olmayan iş var.");
        if (save && list.Count == 0) return Fail("Basılacak iş yok.");

        var result = Optimizer.Run(list, rules);
        if (!result.Ok) { foreach (var e in result.Errors) Log.Write("Dizilim hatası: " + e); return Fail(string.Join(" ", result.Errors)); }
        foreach (var m in result.Materials)
            if (widths != null && widths.TryGetValue(m.Material.Id, out double w) && !m.Choose(w) && save) // ekranda gösterilmeyen bir dizilim basılmasın
                return Fail(Sistem.Tr($"{m.Material.Name}: işler {w:0.#} cm ruloya dizilemedi. Dizilime geri dön, rulo seç."));
        foreach (string x in missing) result.Warnings.Add($"{x} açılamadı, bu baskıda yok.");
        for (int k = 0; k < from.Count; k++)
        {
            var (d, name) = (from[k].Drawing, from.Count > 1 ? Letter(k) + ": " : "");
            foreach (var o in from[k].Orphans) result.Warnings.Add($"{name}Bu notun altında iş bulunamadı, iş listeye girmemiş olabilir: {o}");
            if (d.Notes.Count == 0) result.Warnings.Add(name + "Dosyada okunabilir not yok. Yazılar eğriye çevrilmiş olabilir.");
            if (d.Loose > 0) result.Warnings.Add($"{name}Dosyada {d.Loose} küçük nesne ya da boş çizgi var; bunlar listeye girmedi.");
            if (d.Hidden > 0) result.Warnings.Add($"{name}Gizli ya da yazdırılmayan katmandaki {d.Hidden} grup listeye girmedi.");
            if (!d.ScaleIsOne) result.Warnings.Add(name + "Belgenin çizim ölçeği 1:1 değil.");
            result.Warnings.AddRange(d.Groups.Where(g => g.Note != null).Select(g => name + g.Note));
        }

        foreach (var m in result.Materials)
            foreach (var l in m.Recommended.Rolls)
                foreach (var x in l.Sheets.Where(x => x.ExceedsTarget))
                    result.Warnings.Add(Sistem.Tr($"{m.Material.Name}: 5 metreden uzun tek parça var, bölünmedi; baskı dosyası {Units.ToCm(x.Length) / 100:0.##} metre."));

        string? folder = null;
        if (save)
        {
            string name = from.Count == 1 ? History.SafeName(from[0].File.Name) : $"TOPLU {from.Count} iş";
            folder = Path.Combine(outputDir, $"{name} {DateTime.Now:yyyy-MM-dd HH-mm-ss}");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "isler.csv"), csv.ToString(), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(folder, "sonuc.json"), ResultJson.Write(result));
            LastReport = Path.Combine(folder, "rapor.html");
            File.WriteAllText(LastReport, HtmlReport.Write(result, DateTime.Now, all.Where(j => j.Reading.Text.Length > 0).Select(j => (Tag(j) + j.Groups[0].Name, j.Reading.Text, string.Join(", ", Notes.After(j.Reading.Text)))).ToList(),
                from.Count > 1 ? from.Select((l, k) => (Letter(k), l.File.Name)).ToList() : null));
            Log.Write("Kaydedildi: " + folder);
            string target = LastFolder = folder;
            lock (gate)
            {
                if (busy) return Fail("Baskı dosyası zaten hazırlanıyor. Biraz bekle.");
                busy = true; cancel = false; printState = "yapiliyor"; printError = ""; printed = 0; printFiles = new(); lastProgress = DateTime.UtcNow;
            }
            work.Add(() => Print(result, all, from, target, m => dpis != null && dpis.TryGetValue(m.Id, out int v) ? v : Settings.Dpi(m)));
        }
        return new { sorulacak = ask, malzemeler = result.Materials.Select(m => View(m)).ToList(), uyarilar = result.Warnings, klasor = folder };
    }

    /// <summary>Her çıktı sayfası için bir TIFF. Yarım kalan dosya baskıya gitmesin diye adı ancak bitince ".tif" olur.</summary>
    private void Print(NestingResult result, List<PrintJob> all, List<Loaded> from, string folder, Func<MaterialRule, int> dpiOf)
    {
        string temp = Path.Combine(Path.GetTempPath(), "RuloDizilim", Guid.NewGuid().ToString("N"));
        var art = new Dictionary<string, PrintFile.Art>();
        string half = ""; bool stopped = false;
        var outputs = new List<History.Output>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // Aynı bilgisayar baskı makinesini de yönetiyor olabilir; onun işi önce gelsin.
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        void Priority(System.Diagnostics.ProcessPriorityClass c) { try { me.PriorityClass = c; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) { } }
        if (Sistem.Windows) Priority(System.Diagnostics.ProcessPriorityClass.BelowNormal);
        void Step(double p) { lock (gate) { if (cancel) throw new OperationCanceledException(); printed = p; lastProgress = DateTime.UtcNow; } }
        try
        {
            foreach (var l in from) if (File.GetLastWriteTimeUtc(l.File.Path) != l.Stamp) throw new InvalidOperationException($"{l.File.Name} bu arada değişmiş. Dosyayı yeniden açın.");
            Directory.CreateDirectory(temp);
            var sheets = (from m in result.Materials from l in m.Recommended.Rolls from s in l.Sheets.Select((s, i) => (s, i)) select (m.Material, l, s.s, No: s.i + 1)).ToList();
            var used = (from x in sheets from p in x.l.Placements group x.Material by p.Piece.Job.Id into g select (Job: all.First(j => j.Id == g.Key), Dpi: dpiOf(g.First()))).ToList();
            double Area((PrintJob Job, int Dpi) u) => u.Job.WidthCm * u.Job.HeightCm / 2.54 / 2.54 * u.Dpi * u.Dpi * 4;
            double need = used.Sum(Area) + used.Max(Area) + 5e8, free = new DriveInfo(Path.GetFullPath(temp)).AvailableFreeSpace;
            if (free < need) throw new InvalidOperationException(Sistem.Tr($"Bilgisayarda yer yok: {need / 1e9:0.#} GB boş yer lazım, {free / 1e9:0.#} GB var."));

            int taken = 0;
            foreach (var part in used.GroupBy(u => u.Job.File).OrderBy(g => g.Key).Select(g => g.ToList()))
            source.Export(from[part[0].Job.File].File.Path, part.Select(u => (u.Job.Groups[0], u.Dpi)).ToList(), temp, from[part[0].Job.File].Names, (i, file) =>
            {
                var (job, dpi) = part[i];
                Log.Write(Sistem.Tr($"  alındı: {job.Groups[0].Name}, {dpi} dpi, {new FileInfo(file).Length / 1e6:0} MB, {watch.Elapsed.TotalSeconds:0} sn"));
                art[job.Id] = PrintFile.Match(new TiledImage(file, Path.Combine(temp, taken + ".ham")), job.Groups[0], dpi);
                Step(0.6 * ++taken / used.Count);
            });

            double length = sheets.Sum(x => (double)x.s.Length), before = 0;
            foreach (var (m, l, s, no) in sheets)
            {
                int dpi = dpiOf(m);
                double metres = Units.ToCm(s.Length) / 100;
                // Baskı programları Türkçe harfte takılabilir.
                string name = FormattableString.Invariant($"{Ascii(m.Name)} {l.Roll.WidthCm:0.#}cm {no} - {metres:0.00}m {dpi}dpi.tif");
                half = Path.Combine(folder, name + ".yarim");
                double start = before;
                PrintFile.Write(half, l, s, m, dpi, id => art[id], p => Step(0.6 + 0.4 * (start + p * s.Length) / length));
                var size = PrintFile.Check(half, l, s, m, dpi, id => { var g = all.First(j => j.Id == id).Groups[0]; return (g.WidthCm, g.HeightCm); });
                File.Move(half, Path.Combine(folder, name));
                before += s.Length;
                outputs.Add(new(name, m.Name, m.Id, l.Roll.WidthCm, metres, dpi));
                lock (gate) printFiles.Add(new { ad = name, malzeme = m.Name, kod = m.Id, en = l.Roll.WidthCm, metre = metres, dpi, enCm = size.WidthCm, boyCm = size.HeightCm });
                foreach (var a in art.Values) a.Image.Trim();
                Log.Write(Sistem.Tr($"  yazıldı, ölçüsü denetlendi: {name}, {size.WidthCm:0.00} x {size.HeightCm:0.00} cm, {new FileInfo(Path.Combine(folder, name)).Length / 1e6:0} MB, {watch.Elapsed.TotalSeconds:0} sn"));
            }
            // Bu baskıda hiç işi olmayan dosya basılmış sayılmaz.
            var designs = from.Where((_, k) => used.Any(u => u.Job.File == k)).Select(l => new History.Design(l.File.Name, l.File.Path, File.Exists(l.File.Path) ? l.Stamp : l.File.Modified.ToUniversalTime())).ToList();
            var first = designs[0];
            history.Add(designs.Count == 1 ? new(History.IdOf(folder), first.Ad, first.Yol, first.Surum, DateTime.Now, folder, outputs)
                : new(History.IdOf(folder), $"{designs.Count} iş birlikte", "", first.Surum, DateTime.Now, folder, outputs, designs));
            lock (gate) if (printState == "yapiliyor") printState = "tamam";
        }
        catch (OperationCanceledException)
        {
            // Yarım iş baskıya gitmesin: bu kayıtta yazılanlar silinir.
            Log.Write("Baskı dosyasından vazgeçildi: " + folder);
            stopped = true;
        }
        catch (Exception e)
        {
            Log.Write("HATA baskı dosyası: " + e);
            lock (gate) (printState, printError) = ("hata", e.Message);
        }
        finally
        {
            foreach (var a in art.Values) a.Image.Dispose();
            TiledImage.Release();
            if (Sistem.Windows) Priority(System.Diagnostics.ProcessPriorityClass.Normal);
            try { File.Delete(half.Length > 0 ? half : Path.Combine(temp, "yok")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (stopped)
                try
                {
                    foreach (string n in outputs.Select(o => o.Ad).Concat(new[] { "isler.csv", "sonuc.json", "rapor.html" })) File.Delete(Path.Combine(folder, n));
                    Directory.Delete(folder);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Silinemedi: " + e.Message); }
            lock (gate) { busy = false; if (stopped) printState = ""; Pump(); }
        }
    }

    public static string Letter(int k) => k < 26 ? ((char)('A' + k)).ToString() : Letter(k / 26 - 1) + Letter(k % 26);

    private static string Ascii(string s) => string.Concat(s.Replace('ı', 'i').Normalize(NormalizationForm.FormD).Where(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ' ' or '-')).Trim();

    private static object Fail(string text) => new { hata = text };

    /// <summary>Ekrandaki rulo düğmeleri: tanımlı her en, bir de öneri iki eni birlikte kullanıyorsa o.</summary>
    private static object Options(MaterialResult m)
    {
        object One(double[] widths, Candidate? c) => new
        {
            enler = widths, metre = c?.Rolls.Sum(l => l.LengthCm) / 100, fire = c?.WastePercent, ek = c?.SeamCount,
            oneri = c != null && c == m.Suggested, secili = c != null && c == m.Recommended
        };
        var list = m.Material.Rolls.Select(r => r.WidthCm).Distinct().OrderBy(w => w).Select(w => One(new[] { w }, m.ByWidth.TryGetValue(w, out var c) ? c : null)).ToList();
        if (m.Suggested.Mixed) list.Add(One(m.Suggested.Rolls.Select(l => l.Roll.WidthCm).ToArray(), m.Suggested));
        return list;
    }

    private static object View(MaterialResult m)
    {
        return new
        {
            kod = m.Material.Id, ad = m.Material.Name, dpi = Settings.Dpi(m.Material), bosluk = m.Material.GapCm,
            secenekler = Options(m),
            rulolar = m.Recommended.Rolls.Select(l => new
            {
                en = l.Roll.WidthCm, metre = l.LengthCm / 100, pay = l.Roll.EdgeLeftCm, baski = l.Roll.WidthCm - l.Roll.EdgeLeftCm - l.Roll.EdgeRightCm,
                sayfalar = l.Sheets.Select(s => new
                {
                    boy = Units.ToCm(s.Length),
                    parcalar = l.Placements.Where(p => p.Y >= s.StartY && p.Y < s.StartY + s.Length).Select(p => new
                    {
                        @is = p.Piece.Job.Id, y = Units.ToCm(p.Y - s.StartY), x = Units.ToCm(p.X), don = p.Rotated,
                        kx = Units.ToCm(p.Piece.CropX), ky = Units.ToCm(p.Piece.CropY), kw = Units.ToCm(p.Piece.CropW), kh = Units.ToCm(p.Piece.CropH),
                        kenar = m.Material.BleedCm + m.Material.FinishCm, no = p.Piece.PanelNo, parca = p.Piece.PanelCount
                    }).ToList()
                }).ToList()
            }).ToList()
        };
    }

    public void Dispose()
    {
        bool stuck; lock (gate) { stuck = busy; closing = true; }
        if (!stuck) work.Add(source.Dispose);
        work.CompleteAdding();
        thread.Join(TimeSpan.FromSeconds(stuck ? 1 : 15));
    }
}
