using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace RuloDizilim.Program;

/// <summary>
/// CorelDRAW'u arka planda kullanır. Dosyanın geçici bir kopyası açılır; özgün dosyaya dokunulmaz.
/// Bütün çağrılar aynı STA iş parçacığından yapılmalıdır (<see cref="Station"/> bunu sağlar).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CorelSource : IDrawingSource
{
    // 21: CorelDRAW 2019. Sürümsüz ad kayıtlı değilse kullanılır.
    private static readonly string[] ProgIds = { "CorelDRAW.Application", "CorelDRAW.Application.21" };

    private readonly Func<object> create;
    private readonly Func<object, Dictionary<string, int>> constants;
    private object? app;
    private Dictionary<string, int> cdr = new();
    private bool startedHere;
    private int own;    // bizim başlattığımız CorelDRAW'un işlem numarası
    private int export; // resim almanın bu CorelDRAW'da çalışan yolu

    public CorelSource() : this(Create, Com.Constants) { }

    /// <summary>Testler CorelDRAW yerine taklit bir nesne verir.</summary>
    public CorelSource(Func<object> create, Func<object, Dictionary<string, int>> constants) { this.create = create; this.constants = constants; }

    private static object Create()
    {
        var type = ProgIds.Select(p => Type.GetTypeFromProgID(p)).FirstOrDefault(t => t != null)
            ?? throw new InvalidOperationException("Bu bilgisayarda CorelDRAW bulunamadı.");
        return Activator.CreateInstance(type)!;
    }

    public List<DrawingFile> List(string folder) => CdrFiles.List(folder);
    public (byte[] Image, string Type)? Preview(string path) => CdrFiles.Preview(path);

    public Drawing Read(string path, Action<int, int> progress, IReadOnlyList<Notes.Name> names, bool view = false)
    {
        progress(0, 0);
        string temp = Path.Combine(Path.GetTempPath(), "RuloDizilim", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try { return WithCopy(path, temp, (corel, doc) => ReadCopy(corel, doc, temp, progress, names, view)); }
        finally { try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    public void Export(string path, IReadOnlyList<(DrawnGroup Group, int Dpi)> wanted, string temp, IReadOnlyList<Notes.Name> names, Action<int, string> ready) =>
        WithCopy(path, temp, (corel, doc) =>
        {
            var found = Sort(Collect(corel, doc, temp, names, () => { }, out _, out _, out _));
            for (int i = 0; i < wanted.Count; i++)
            {
                var (g, dpi) = wanted[i];
                var f = g.Order < found.Count ? found[g.Order] : null;
                bool Same(double a, double b) => Math.Abs(a - b) < 0.02;
                if (f == null || f.Page != g.Page || !Same(f.Left, g.Box.X) || !Same(f.Top, g.Box.Top) || !Same(f.W, g.Box.W) || !Same(f.H, g.Box.H))
                    throw new InvalidOperationException($"{g.Name} dosyada aynı yerde bulunamadı. Dosyayı yeniden açın.");
                string file = Path.Combine(temp, i + ".tif");
                Picture(corel, doc, f, file, "cdrTIFF", "cdrCMYKColorImage", dpi);
                ready(i, file);
                File.Delete(file);
            }
            return 0;
        });

    /// <summary>Dosyanın geçici kopyasını açar, işi yaptırır, kapatır.</summary>
    private T WithCopy<T>(string path, string temp, Func<object, object, T> job)
    {
        string copy = Path.Combine(temp, "is.cdr");
        reading = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        // Dosya o sırada tasarımcıda açık olabilir.
        using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var to = File.Create(copy)) from.CopyTo(to);
        object corel = Connect();
        // Tasarımcının açık belgesi varsa iş bitince yeniden öne alınır.
        object? before = Com.Get<int>(Com.Get(corel, "Documents"), "Count") > 0 ? Com.Call(corel, "ActiveDocument") : null;
        object doc = Com.Get(corel, "OpenDocument", copy);
        try
        {
            Com.Set(doc, "Unit", Constant("cdrCentimeter"));
            return job(corel, doc);
        }
        finally
        {
            Quietly(() => Com.Set(doc, "Dirty", false)); // kopya için kaydetme sorusu çıkmasın
            Quietly(() => Com.Call(doc, "Close"));
            if (before != null) Quietly(() => Com.Call(before, "Activate"));
        }
    }

    private static int Running() => Process.GetProcessesByName("CorelDRW").Length;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);

    /// <summary>Kimse o anda CorelDRAW'ın başında değil: öndeki pencere CorelDRAW değilse, açık olsa da resim alınabilir.</summary>
    public bool Free
    {
        get
        {
            _ = GetWindowThreadProcessId(GetForegroundWindow(), out int id);
            try { using var p = Process.GetProcessById(id); return !p.ProcessName.Equals("CorelDRW", StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
        }
    }

    /// <summary>Yalnızca CorelDRAW kapalıyken ya da açık olan tek CorelDRAW bizim gizlice açtığımızken doğrudur.</summary>
    private bool Hidden
    {
        get
        {
            int n = Running();
            if (n == 0) return true;
            if (n > 1 || app == null || !startedHere) return false;
            try { return !Com.Get<bool>(app, "Visible") && Com.Get<int>(Com.Get(app, "Documents"), "Count") == 0; }
            catch (Exception e) when (e is InvalidOperationException or COMException or InvalidComObjectException or InvalidCastException) { return false; }
        }
    }

    private static readonly TimeSpan ShootLimit = TimeSpan.FromSeconds(120);

    public Overview Shoot(string path, IReadOnlyList<Notes.Name> names, Func<bool> stop, Action<double, double> step)
    {
        string temp = Path.Combine(Path.GetTempPath(), "RuloDizilim", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        bool quiet = Hidden;
        // Eksik yazı tipi penceresi gibi bir şey görünmeyen CorelDRAW'u kilitlerse bütün işler bekler; yalnızca kendi açtığımız kapatılır.
        using var guard = new Timer(_ =>
        {
            if (!quiet || own == 0) return;
            Log.Write("Önizleme çok uzun sürdü, arka plandaki CorelDRAW kapatılıyor.");
            try { using var p = Process.GetProcessById(own); if (p.ProcessName.Equals("CorelDRW", StringComparison.OrdinalIgnoreCase)) p.Kill(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { Log.Write(e.Message); }
        }, null, ShootLimit, Timeout.InfiniteTimeSpan);
        void Check() { if (stop()) throw new OperationCanceledException(); }
        try
        {
            step(0.03, 0.35);
            return WithCopy(path, temp, (corel, doc) =>
            {
                step(0.35, 0.6);
                var notes = new List<DrawnNote>();
                Check();
                // Yazılar okunamazsa resim yine de gösterilir.
                try { Collect(corel, doc, temp, names, Check, out notes, out _, out _); }
                catch (Exception e) when (e is InvalidOperationException or InvalidCastException) { Log.Write("Önizlemede yazılar okunamadı: " + e.Message); }
                step(0.6, 0.7);
                return Whole(corel, doc, temp, notes, Check, (a, b) => step(0.6 + 0.4 * a, 0.6 + 0.4 * b));
            });
        }
        finally { try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Her sayfanın, içindeki bütün iş ve yazılarla resmi.</summary>
    private Overview Whole(object corel, object doc, string temp, List<DrawnNote> notes, Action check, Action<double, double>? step = null)
    {
        byte[]? small = null;
        var list = new List<byte[]>();
        var areas = new List<Overview.Area>();
        object pages = Com.Get(doc, "Pages");
        int count = Com.Get<int>(pages, "Count");
        for (int p = 1; p <= count && list.Count < 12; p++)
        {
            check();
            object page = Com.Get(pages, "Item", p);
            if (SelectAll(doc, page) is not { } box) continue;
            step?.Invoke((p - 1d) / count, (double)p / count);
            byte[] Take(int pixels)
            {
                check();
                string file = Path.Combine(temp, Guid.NewGuid().ToString("N") + ".png");
                int dpi = Math.Max(1, Math.Min(300, (int)Math.Ceiling(pixels / (Math.Max(box.W, box.H) / 2.54))));
                try { Save(corel, doc, box, file, "cdrPNG", "cdrRGBColorImage", dpi); }
                catch (InvalidOperationException) when (dpi < 10) { Save(corel, doc, box, file, "cdrPNG", "cdrRGBColorImage", 10); }
                return File.ReadAllBytes(file);
            }
            small ??= Take(1100);
            list.Add(Take(2600));
            areas.Add(new(p, box.X, box.Y, box.W, box.H));
        }
        return list.Count > 0 ? new Overview(small!, list, "image/png") { Notes = Overview.InOrder(notes), Areas = areas } : throw new InvalidOperationException("Dosyada görünen nesne yok.");
    }

    /// <summary>Sayfadaki her şeyi seçer; sayfanın dışına konmuş işler de girer. Sayfa boşsa null.</summary>
    private static Box? SelectAll(object doc, object page)
    {
        object shapes = Com.Get(page, "Shapes");
        int count = Com.Get<int>(shapes, "Count");
        if (count == 0) return null;
        Com.Call(page, "Activate");
        Com.Call(doc, "ClearSelection");
        try
        {
            object all = Com.Get(shapes, "All");
            var box = Area(all, true);
            Com.Call(all, "CreateSelection");
            // Gizli katmandakiler seçilmez; resim yamulmasın diye gerçekten seçilenin ölçüsü alınır.
            try { return Area(Com.Get(doc, "SelectionRange"), true); }
            catch (Exception e) when (e is InvalidOperationException or InvalidCastException) { return box; }
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidCastException) { Log.Write("Toplu seçim olmadı, tek tek seçiliyor: " + e.Message); }
        var boxes = new List<Box>();
        for (int i = 1; i <= count; i++)
        {
            object s = Com.Get(shapes, "Item", i);
            if (!Com.Get<bool>(Com.Get(s, "Layer"), "Visible")) continue;
            Com.Call(s, boxes.Count == 0 ? "CreateSelection" : "AddToSelection");
            boxes.Add(Area(s, true));
        }
        return boxes.Count == 0 ? null : Pieces.Union(boxes);
    }

    private object Connect()
    {
        if (app != null)
        {
            try { Com.Get<int>(Com.Get(app, "Documents"), "Count"); return app; }
            catch (Exception e) when (e is InvalidOperationException or COMException or InvalidComObjectException) { app = null; } // kapatılmış; yeniden başlat
        }
        Com.RetryWhenBusy();
        startedHere = Running() == 0;
        app = create();
        own = startedHere ? Process.GetProcessesByName("CorelDRW").Select(p => p.Id).FirstOrDefault() : 0;
        cdr = constants(app);
        return app;
    }

    private int Constant(string name) => cdr.TryGetValue(name, out int v) ? v
        : throw new InvalidOperationException($"CorelDRAW sabiti okunamadı: {name}");

    private static List<Found> Sort(List<Found> found) =>
        found.OrderBy(g => g.Leftover).ThenBy(g => g.Page).ThenByDescending(g => Math.Floor(g.Top / 10)).ThenBy(g => g.Left).ToList();

    private Drawing ReadCopy(object corel, object doc, string temp, Action<int, int> progress, IReadOnlyList<Notes.Name> names, bool view)
    {
        var found = Sort(Collect(corel, doc, temp, names, () => progress(0, 0), out var notes, out int loose, out int hidden));
        var groups = new List<DrawnGroup>();
        foreach (var g in found)
        {
            string name = g.Name.Length > 0 ? g.Name : $"S{g.Page} Grup {groups.Count + 1:00}", file = Path.Combine(temp, groups.Count + ".png");
            // Uzun kenar yaklaşık 700 piksel olsun.
            Picture(corel, doc, g, file, "cdrPNG", "cdrRGBColorImage", Math.Max(1, Math.Min(300, (int)Math.Ceiling(700 / (Math.Max(g.Outer.W, g.Outer.H) / 2.54)))));
            string? note = g.Outer.W - g.W > 0.05 || g.Outer.H - g.H > 0.05
                ? FormattableString.Invariant($"{name}: dış çizgisiyle birlikte {g.Outer.W:0.##} x {g.Outer.H:0.##} cm") : null;
            groups.Add(new DrawnGroup(name, Math.Round(g.W, 2), Math.Round(g.H, 2), File.ReadAllBytes(file), "image/png", note)
            {
                Page = g.Page, Box = Where(g), Outer = g.Outer, Order = groups.Count, PhotoOnly = g.Photo, Leftover = g.Leftover, Doubt = g.Doubt
            });
            progress(groups.Count, found.Count);
        }
        Overview? all = null;
        // Genel görünüm alınamasa da iş açılır.
        if (view) try { all = Whole(corel, doc, temp, notes, () => progress(groups.Count, found.Count)); }
            catch (Exception e) when (e is InvalidOperationException or IOException) { Log.Write("Genel görünüm alınamadı: " + e.Message); }
        return new Drawing(groups, loose, hidden, ScaleIsOne(doc)) { Notes = notes, View = all };
    }

    /// <summary>Net ölçü (Left, Top, W, H) ve dış çizgisiyle kapladığı yer, bütün parçaları birlikte.</summary>
    private sealed record Found(object Page_, object Shape, int Page, string Name, double Left, double Top, double W, double H, Box Outer, bool Photo)
    {
        /// <summary>Birlikte seçilecek öteki parçalar.</summary>
        public List<object> Parts { get; init; } = new();
        public bool Leftover { get; init; }
        public string? Doubt { get; init; }
    }

    /// <summary>En üst düzeydeki, görünen ve yazdırılan bütün nesneler okunur; neyin tek iş olduğuna <see cref="Pieces"/> karar verir.</summary>
    private List<Found> Collect(object corel, object doc, string temp, IReadOnlyList<Notes.Name> names, Action tick, out List<DrawnNote> notes, out int loose, out int hidden)
    {
        hidden = 0;
        int inGroup = 0;
        int group = Constant("cdrGroupShape"), text = cdr.GetValueOrDefault("cdrTextShape", -1), photo = cdr.GetValueOrDefault("cdrBitmapShape", -1), noFill = cdr.GetValueOrDefault("cdrNoFill", 0);
        // Ölçü çizgisi, kılavuz ve bağlantı çizgisi hiçbir zaman baskı değildir.
        var marks = cdr.Where(c => c.Key.StartsWith("cdr", StringComparison.Ordinal) && c.Key.EndsWith("Shape", StringComparison.Ordinal) && (c.Key.Contains("Dimension") || c.Key.Contains("Guideline") || c.Key.Contains("Connector"))).Select(c => c.Value).ToHashSet();
        int curve = cdr.GetValueOrDefault("cdrCurveShape", -1);
        var things = new List<Thing>();
        var maybe = new List<int>();        // yazıları eğriye çevrilmiş not olabilir
        var onlyNote = new HashSet<int>();  // yazdırılmayan katmanda: not değilse listeye girmez
        var real = new List<(object Page, object Shape, Box Outer)>();
        object pages = Com.Get(doc, "Pages");
        int pageCount = Com.Get<int>(pages, "Count");
        for (int p = 1; p <= pageCount; p++)
        {
            object page = Com.Get(pages, "Item", p), shapes = Com.Get(page, "Shapes");
            int count = Com.Get<int>(shapes, "Count");
            void Add(object s, Kind kind, string t = "", bool isPhoto = false, bool empty = false) { things.Add(new Thing(p, Area(s, false), kind, t, isPhoto, empty)); real.Add((page, s, Area(s, true))); }
            for (int i = 1; i <= count; i++)
            {
                object s = Com.Get(shapes, "Item", i);
                int type = Com.Get<int>(s, "Type");
                if (marks.Contains(type)) continue;
                if (type == text)
                {
                    // Not yazdırılmayan katmanda da olabilir, gizli katmanda olamaz.
                    string t = ReadText(s);
                    if (t.Length == 0 && Com.Get<bool>(Com.Get(s, "Layer"), "Visible")) { maybe.Add(things.Count); if (!Prints(s)) onlyNote.Add(things.Count); Add(s, Kind.Shape); }
                    else if (t.Length > 0 && (Notes.IsNote(t, names) ? Com.Get<bool>(Com.Get(s, "Layer"), "Visible") : Prints(s))) Add(s, Kind.Text, t);
                    continue;
                }
                if (Com.Call(s, "ParentGroup") != null) { inGroup++; continue; }
                if (type != group)
                {
                    if (type != photo && (type == curve || curve < 0) && Lettered(s))
                    {
                        maybe.Add(things.Count);
                        if (!Prints(s) && Com.Get<bool>(Com.Get(s, "Layer"), "Visible")) { onlyNote.Add(things.Count); Add(s, Kind.Shape); continue; }
                        if (!Prints(s)) maybe.RemoveAt(maybe.Count - 1);
                    }
                    if (Prints(s)) Add(s, type == photo ? Kind.Photo : Kind.Shape, "", type == photo, type != photo && NoFill(s, noFill));
                    continue;
                }
                if (!Prints(s)) { hidden++; Log.Write($"Gizli ya da yazdırılmayan katmanda grup: {Area(s, false)}"); continue; }
                var inside = SmallGroup(s);
                if (inside.Count > 0 && inside.All(c => c.Type == text))
                {
                    string all = string.Join(" ", inside.Select(c => ReadText(c.Shape)));
                    if (Notes.LooksLikeNote(all, names)) { Add(s, Kind.Text, all); continue; }
                }
                if (OnlyLetters(s, curve, text)) maybe.Add(things.Count);
                Add(s, Kind.Group, "", inside.Count > 0 && inside.All(c => c.Type == photo));
            }
        }
        // Yazı biçiminde duran çizimler resminden okunur. Bir tasarımın üstündekiler onun parçasıdır, bakılmaz.
        var look = maybe.Where(i => things[i].Box is var b && b.H >= 0.3 && b.W >= 0.8 * b.H && b.W <= 90 * b.H
            && !things.Where((t, j) => j != i && !t.Empty && t.Kind != Kind.Text && t.Page == things[i].Page && t.Box.Area > b.Area * 1.5 && t.Box.Holds(b))
                .Any(t => t.Kind == Kind.Group || t.Photo || !things.Any(o => o.Kind == Kind.Group && o.Page == t.Page && t.Box.Holds(o.Box))))
            .OrderByDescending(i => things[i].Box.W >= 2 * things[i].Box.H).ThenByDescending(i => things[i].Box.H).ToList();
        if (look.Count > MostLooks) Log.Write($"Resminden okunacak {look.Count} çizim var, ilk {MostLooks} tanesine bakıldı.");
        foreach (int i in look.Take(MostLooks))
        {
            tick();
            if (Look(corel, doc, temp, real[i].Page, real[i].Shape, things[i], real[i].Outer, names) is { } seen) things[i] = things[i] with { Kind = Kind.Text, Text = seen.Text, Eye = seen.Sure, Empty = false };
        }
        foreach (int i in onlyNote.Where(i => things[i].Kind != Kind.Text).OrderByDescending(i => i)) { things.RemoveAt(i); real.RemoveAt(i); }

        var r = Pieces.Find(things, names);
        notes = r.Notes.Select(i => new DrawnNote(things[i].Page, things[i].Box, things[i].Text) { Eye = things[i].Eye }).ToList();
        loose = r.Dropped + inGroup;
        return r.List.Select(x =>
        {
            var outer = Pieces.Union(x.Parts.Append(x.Main).Select(i => real[i].Outer));
            return new Found(real[x.Main].Page, real[x.Main].Shape, things[x.Main].Page, Clean(Com.Call(real[x.Main].Shape, "Name") as string), x.Box.X, x.Box.Top, x.Box.W, x.Box.H, outer, x.Photo)
            { Parts = x.Parts.Select(i => real[i].Shape).ToList(), Leftover = x.Leftover, Doubt = x.Doubt };
        }).ToList();
    }

    private const int MostLooks = 80;
    private string reading = "";
    // Aynı dosya önizlemede, açılışta ve baskıda okunur; her çizime bir kez bakılır, sonuç hep aynı kalır.
    private readonly Dictionary<string, Sight.Seen?> looked = new();

    /// <summary>Çizim bir baskı notuysa okunanı, değilse null.</summary>
    private Sight.Seen? Look(object corel, object doc, string temp, object page, object shape, Thing t, Box outer, IReadOnlyList<Notes.Name> names)
    {
        string key = FormattableString.Invariant($"{reading}|{t.Page}|{t.Box.X:0.###}|{t.Box.Y:0.###}|{t.Box.W:0.###}|{t.Box.H:0.###}|{string.Join(",", names.Select(n => n.Text))}");
        if (!looked.TryGetValue(key, out var seen))
        {
            string file = Path.Combine(temp, "yazi" + looked.Count + ".png");
            try
            {
                Com.Call(page, "Activate");
                Com.Call(doc, "ClearSelection");
                Com.Call(shape, "CreateSelection");
                // Tek satırsa harfler yaklaşık 80 nokta; birkaç satır olabilecek kadar yüksekse daha büyük.
                double high = outer.W >= 4 * outer.H ? 80 : 240, dpi = Math.Min(high / (outer.H / 2.54), 4000 / (outer.W / 2.54));
                Save(corel, doc, outer, file, "cdrPNG", "cdrRGBColorImage", Math.Max(1, Math.Min(600, (int)Math.Ceiling(dpi))));
                seen = Sight.Read(File.ReadAllBytes(file), names.Select(n => n.Text));
                Log.Write(Sistem.Tr($"  resminden okundu s{t.Page} ({t.Box.X:0.#}; {t.Box.Y:0.#}; {t.Box.W:0.#}×{t.Box.H:0.#}): {(seen == null ? "yazı değil" : $"{seen.Text} (güven {seen.Sure:0.00}, bilinen {seen.Known:0.00})")}"));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or InvalidCastException) { Log.Write("Çizimin yazısına bakılamadı: " + e.Message); }
            if (looked.Count > 5000) looked.Clear();
            looked[key] = seen;
        }
        return seen != null && seen.Known >= 0.5 && Notes.IsNote(seen.Text, names) ? seen : null;
    }

    /// <summary>Eğriye çevrilmiş yazı en az üç ayrı kapalı çizgiden oluşur. Sayı okunamıyorsa bakmaya değer sayılır.</summary>
    private static bool Lettered(object s)
    {
        try { return Com.Get<int>(Com.Get(Com.Get(s, "Curve"), "SubPaths"), "Count") >= 3; }
        catch (Exception e) when (e is InvalidOperationException or InvalidCastException or COMException) { return true; }
    }

    /// <summary>İçinde yalnızca çizgi ya da (okunamamış) yazı olan küçük grup.</summary>
    private static bool OnlyLetters(object s, int curve, int text)
    {
        object shapes = Com.Get(s, "Shapes");
        int count = Com.Get<int>(shapes, "Count");
        if (count is < 1 or > 150) return false;
        for (int i = 1; i <= count; i++) if (Com.Get<int>(Com.Get(shapes, "Item", i), "Type") is var type && type != curve && type != text) return false;
        return true;
    }

    private static bool Prints(object s)
    {
        object layer = Com.Get(s, "Layer");
        return Com.Get<bool>(layer, "Visible") && Com.Get<bool>(layer, "Printable");
    }

    /// <summary>İçi boş, yalnızca çizgi mi? PowerClip kabı boş görünür ama içinde tasarım vardır. Okunamıyorsa dolu sayılır.</summary>
    private static bool NoFill(object s, int noFill)
    {
        try { return Com.Get<int>(Com.Get(s, "Fill"), "Type") == noFill && Com.Call(s, "PowerClip") == null; }
        catch (Exception e) when (e is InvalidOperationException or InvalidCastException or COMException) { return false; }
    }

    private static Box Where(Found f) => new(f.Left, f.Top - f.H, f.W, f.H);

    private static Box Area(object shape, bool outline) { var (x, y, w, h) = Box(shape, outline); return new Box(x, y, w, h); }

    /// <summary>En çok 8 parçalı grubun içindekiler; daha kalabalık gruplar tasarımdır, tek tek sorulmaz.</summary>
    private static List<(int Type, object Shape)> SmallGroup(object s)
    {
        object shapes = Com.Get(s, "Shapes");
        int count = Com.Get<int>(shapes, "Count");
        return count > 8 ? new() : Enumerable.Range(1, count).Select(i => Com.Get(shapes, "Item", i)).Select(c => (Com.Get<int>(c, "Type"), c)).ToList();
    }

    private static string ReadText(object shape)
    {
        try { return Regex.Replace(Com.Get<string>(Com.Get(Com.Get(shape, "Text"), "Story"), "Text"), @"\s+", " ").Trim(); }
        catch (Exception e) when (e is InvalidOperationException or InvalidCastException or COMException) { Log.Write("Yazı okunamadı: " + e.Message); return ""; }
    }

    private static (double X, double Y, double W, double H) Box(object shape, bool outline)
    {
        var a = new object?[] { 0d, 0d, 0d, 0d, outline };
        Com.CallOut(shape, "GetBoundingBox", 4, a);
        var (x, y, w, h) = (Convert.ToDouble(a[0]), Convert.ToDouble(a[1]), Convert.ToDouble(a[2]), Convert.ToDouble(a[3]));
        if (w <= 0 && h <= 0) // çıkış değerleri dönmediyse
            (x, y, w, h) = (Com.Get<double>(shape, "LeftX"), Com.Get<double>(shape, "BottomY"), Com.Get<double>(shape, "SizeWidth"), Com.Get<double>(shape, "SizeHeight"));
        // Ölçüsüz bir grup sessizce 0 cm olarak dizilmesin.
        return w > 0 || h > 0 ? (x, y, w, h) : throw new InvalidOperationException("Bir grubun ölçüsü okunamadı.");
    }

    /// <summary>Seçili işi dosyaya verir. En/boy verilmez, CorelDRAW çözünürlükten hesaplar.</summary>
    private void Picture(object corel, object doc, Found g, string file, string format, string colors, int dpi)
    {
        Com.Call(g.Page_, "Activate");
        Com.Call(doc, "ClearSelection");
        Com.Call(g.Shape, "CreateSelection");
        foreach (object part in g.Parts) Com.Call(part, "AddToSelection");
        Save(corel, doc, g.Outer, file, format, colors, dpi);
    }

    /// <summary>O anda seçili olanı dosyaya verir.</summary>
    private void Save(object corel, object doc, Box size, string file, string format, string colors, int dpi)
    {
        int filter = Constant(format), selection = Constant("cdrSelection"), kind = Constant(colors), smooth = Constant("cdrNormalAntiAliasing");
        var bitmap = new object?[] { file, filter, selection, kind, 0, 0, dpi, dpi, smooth };
        object? Palette(string _) => null;
        object? RealPalette(string p) => p.Contains("Palette", StringComparison.OrdinalIgnoreCase) ? Com.Get(corel, "CreateStructPaletteOptions") : null;
        object Options()
        {
            object o = Com.Get(corel, "CreateStructExportOptions");
            Com.Set(o, "ImageType", kind); Com.Set(o, "AntiAliasingType", smooth);
            Com.Set(o, "ResolutionX", dpi); Com.Set(o, "ResolutionY", dpi);
            Com.Set(o, "SizeX", Math.Max(1, (int)Math.Round(size.W / 2.54 * dpi))); Com.Set(o, "SizeY", Math.Max(1, (int)Math.Round(size.H / 2.54 * dpi)));
            return o;
        }
        // Çalışan ilk yol sonraki resimlerde de kullanılır.
        var ways = new Func<object?>[]
        {
            () => Com.CallFull(doc, "ExportBitmap", bitmap, Palette),
            () => Com.CallFull(doc, "ExportBitmap", bitmap, RealPalette),
            () => Com.CallFull(doc, "ExportEx", new[] { file, filter, selection, Options() }, Palette),
            () => Com.CallFull(doc, "ExportEx", new[] { file, filter, selection, Options() }, RealPalette),
            () => Com.Call(doc, "ExportBitmap", bitmap)
        };
        var errors = new List<string>();
        for (; export < ways.Length; export++)
        {
            try
            {
                if (ways[export]() is { } writer) Com.Call(writer, "Finish");
                if (new FileInfo(file) is { Exists: true, Length: > 0 }) return;
                errors.Add("dosya oluşmadı");
            }
            catch (InvalidOperationException e) { errors.Add(e.Message); }
            Log.Write($"Resim alma yolu {export + 1} olmadı ({size.W:0.##} x {size.H:0.##} cm, {format}, {dpi} dpi): {errors[^1]}");
        }
        export = 0;
        Log.Write(Com.Describe(doc, "ExportBitmap"));
        Log.Write(Com.Describe(doc, "ExportEx"));
        throw new InvalidOperationException(FormattableString.Invariant($"Resim alınamadı ({size.W:0.##} x {size.H:0.##} cm, {dpi} dpi). {errors[0]}"));
    }

    private static bool ScaleIsOne(object doc)
    {
        try { return Math.Abs(Com.Get<double>(doc, "WorldScale") - 1) < 0.0001; }
        catch (InvalidOperationException) { return true; } // eski sürümlerde yok
    }

    private static string Clean(string? t) => (t ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Replace(';', ',').Trim(' ', '#');

    private static void Quietly(Action a)
    {
        try { a(); } catch (Exception e) when (e is InvalidOperationException or COMException) { Log.Write("Kapatma: " + e.Message); }
    }

    /// <summary>CorelDRAW'u biz başlattıysak ve içinde açık belge kalmadıysa kapatır.</summary>
    public void Dispose()
    {
        if (app == null || !startedHere) return;
        Quietly(() => { if (Com.Get<int>(Com.Get(app, "Documents"), "Count") == 0) Com.Call(app, "Quit"); });
        app = null;
    }
}
