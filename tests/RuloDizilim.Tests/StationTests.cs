using System.Text;
using System.Text.Json;
using RuloDizilim.Program;

namespace RuloDizilim.Tests;

public sealed class StationTests : IDisposable
{
    private sealed class FakeSource : IDrawingSource
    {
        public Func<Action<int, int>, Drawing> OnRead = _ => new Drawing(new(), 0, 0, true);
        public bool Disposed;
        public List<DrawingFile> List(string folder) => Files;
        public List<DrawingFile> Files = new() { new("a.cdr", "İş/1", DateTime.Today) };
        public Func<string, Drawing>? OnReadPath;
        public (byte[] Image, string Type)? Preview(string path) => null;
        public bool Free { get; set; } = true;
        public Func<string, Func<bool>, Overview> OnShoot = (_, _) => throw new InvalidOperationException("resim yok");
        public Overview Shoot(string path, IReadOnlyList<Notes.Name> names, Func<bool> stop, Action<double, double> step) { step(0.4, 0.6); return OnShoot(path, stop); }
        public Drawing Read(string path, Action<int, int> progress, IReadOnlyList<Notes.Name> names, bool view = false) => OnReadPath != null ? OnReadPath(path) : OnRead(progress);
        public void Export(string path, IReadOnlyList<(DrawnGroup Group, int Dpi)> wanted, string temp, IReadOnlyList<Notes.Name> names, Action<int, string> ready) => throw new InvalidOperationException("taklit");
        public void Dispose() => Disposed = true;
    }

    private readonly string dir = Path.Combine(Path.GetTempPath(), "rd-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSource source = new();
    private Station? station;

    public void Dispose() { station?.Dispose(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    private static Settings.MaterialForm Mat(string? kod, string ad, params double[] en) => new(kod, ad, en.ToList(), 1, 1.5, 0, 1);
    private static DrawnGroup G(string name, double w, double h, string image) => new(name, w, h, Encoding.UTF8.GetBytes(image), "image/png");

    private Station Start(TimeSpan? patience = null)
    {
        var s = new Settings(Path.Combine(dir, "ayar"));
        Assert.Empty(s.Save(new("x", "1234", new() { Mat("FOLYO", "Folyo", 137), Mat("BRANDA", "Branda", 160) }), checkFolder: false));
        return station = new Station(source, s, Path.Combine(dir, "cikti"), patience);
    }

    private static JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);

    private JsonElement Open(string until)
    {
        string id = Json(station!.Files())[0].GetProperty("id").GetString()!;
        Assert.Null(station.Open(id));
        for (int i = 0; i < 400; i++)
        {
            var d = Json(station.Status());
            if (d.GetProperty("durum").GetString() == until) return d;
            Thread.Sleep(10);
        }
        throw new TimeoutException(Json(station.Status()).ToString());
    }

    private void Sample() => source.OnRead = _ => new Drawing(new()
    {
        G("S1 Grup 01", 20, 8, "wc"), G("S1 Grup 02", 20, 8, "wc"), G("S1 Grup 03", 20, 8, "çıkış"), G("S1 Grup 04", 50, 40, "menü")
    }, 5, 0, true);

    private JsonElement Shot(string id, string until)
    {
        for (int i = 0; i < 500; i++)
        {
            var g = Json(station!.Shooting()).GetProperty(id);
            if (g.GetProperty("durum").GetString() == until) return g;
            Thread.Sleep(10);
        }
        throw new TimeoutException(Json(station!.Shooting()).ToString());
    }

    private static readonly Overview Shown = new(new byte[] { 1 }, new() { new byte[] { 2 }, new byte[] { 3 } }, "image/png") { Notes = new() { "Köşe Büfe", "5 mm dekota üzeri folyo baskı" } };

    [Fact]
    public void Genel_gorunum_bir_kez_alinir_yazilariyla_saklanir()
    {
        int shots = 0;
        source.OnShoot = (_, _) => { shots++; return Shown; };
        var s = Start();
        string id = Json(s.Files())[0].GetProperty("id").GetString()!;
        Assert.Null(s.Shot(id, 0));
        s.Want(id, false);
        var g = Shot(id, "hazir");
        Assert.Equal(2, g.GetProperty("sayfa").GetInt32());
        Assert.Equal("Folyo", g.GetProperty("malzeme")[0].GetString());
        Assert.Equal("5 mm dekota üzerine", g.GetProperty("ek")[0].GetString());
        Assert.Equal(("5 mm dekota üzeri folyo baskı", true), (g.GetProperty("yazilar")[0].GetProperty("yazi").GetString(), g.GetProperty("yazilar")[0].GetProperty("baski").GetBoolean())); // baskı notu başta
        s.Dispose();
        // Program yeniden açılınca dosya değişmediyse CorelDRAW'a gidilmez.
        station = s = new Station(source, new Settings(Path.Combine(dir, "ayar")), Path.Combine(dir, "cikti"));
        s.Files(); s.Want(id, true);
        Assert.Equal(2, Shot(id, "hazir").GetProperty("yazilar").GetArrayLength());
        Assert.Equal(new byte[] { 3 }, s.Shot(id, 2)!.Value.Image); Assert.Null(s.Shot(id, 3));
        Assert.Equal(1, shots);
        source.Files = new() { source.Files[0] with { Modified = DateTime.Today.AddHours(1) } };
        s.Files();
        Assert.Null(s.Shot(id, 0)); // dosya değişti
    }

    [Fact]
    public void Tasarimci_calisirken_kendiliginden_dosya_acilmaz_basinca_acilir()
    {
        int shots = 0;
        source.Free = false;
        source.OnShoot = (_, _) => { shots++; return Shown; };
        var s = Start();
        string id = Json(s.Files())[0].GetProperty("id").GetString()!;
        s.Want(id, false);
        for (int i = 0; i < 300 && !Json(s.Shooting()).GetProperty(id).GetProperty("mesgul").GetBoolean(); i++) Thread.Sleep(10);
        Assert.True(Shot(id, "bekliyor").GetProperty("mesgul").GetBoolean());
        Assert.Equal(0, shots);
        s.Want(id, true); Shot(id, "hazir");
        Assert.Equal(1, shots);
    }

    [Fact]
    public void Resimler_basmadan_sirayla_gelir_yuzdesi_yazar_CorelDRAW_birakilinca_surer()
    {
        var order = new List<string>();
        var open = new ManualResetEventSlim();
        source.Free = false;
        source.Files = Enumerable.Range(0, 3).Select(i => source.Files[0] with { Path = $"is{i}.cdr", Name = "is" + i }).ToList();
        source.OnShoot = (path, _) => { order.Add(path); open.Wait(60000); return Shown; };
        var s = Start();
        var ids = Json(s.Files()).EnumerateArray().Select(f => f.GetProperty("id").GetString()!).ToList();
        s.WantAll();
        Assert.All(ids, id => Assert.Equal("bekliyor", Json(s.Shooting()).GetProperty(id).GetProperty("durum").GetString()));
        Thread.Sleep(100); Assert.Empty(order);
        source.Free = true; // tasarımcı başka pencereye geçti
        for (int i = 0; i < 500 && order.Count == 0; i++) Thread.Sleep(10);
        Assert.InRange(Json(s.Shooting()).GetProperty(ids[0]).GetProperty("yuzde").GetInt32(), 40, 59);
        Assert.Equal(JsonValueKind.Null, Json(s.Shooting()).GetProperty(ids[1]).GetProperty("yuzde").ValueKind);
        open.Set();
        foreach (string id in ids) Shot(id, "hazir");
        Assert.Equal(new[] { "is0.cdr", "is1.cdr", "is2.cdr" }, order);
        s.Files(); s.WantAll(); Thread.Sleep(50); Assert.Equal(3, order.Count);
    }

    [Fact]
    public void Resmi_alinamayan_dosya_durmadan_denenmez_ama_basinca_denenir()
    {
        int shots = 0;
        source.OnShoot = (_, _) => { shots++; throw new InvalidOperationException("bozuk"); };
        var s = Start();
        string id = Json(s.Files())[0].GetProperty("id").GetString()!;
        s.Want(id, false); Shot(id, "yok"); s.Want(id, false); Thread.Sleep(50);
        Assert.Equal(1, shots);
        s.Want(id, true); Shot(id, "yok");
        Assert.Equal(2, shots);
        Sample(); Open("hazir"); // işin kendisi yine açılır
    }

    [Fact]
    public void Is_acilinca_resim_alma_birakilir_sonra_surer()
    {
        int shots = 0, left = 0;
        source.OnShoot = (_, stop) =>
        {
            if (Interlocked.Increment(ref shots) > 1) return Shown;
            while (!stop()) Thread.Sleep(5);
            left++; throw new OperationCanceledException();
        };
        var s = Start(); Sample();
        string id = Json(s.Files())[0].GetProperty("id").GetString()!;
        s.Want(id, false);
        while (Volatile.Read(ref shots) == 0) Thread.Sleep(5);
        Open("hazir");
        Assert.Equal(1, left);
        Shot(id, "hazir");
    }

    [Fact]
    public void Acilirken_geri_gelinir_baska_dosya_acilir_ayni_dosya_yeniden_yuklenmez()
    {
        int reads = 0, stopped = 0;
        source.OnRead = progress =>
        {
            reads++;
            try { for (int i = 0; i < 1000; i++) { progress(i, 1000); Thread.Sleep(5); } }
            catch (OperationCanceledException) { stopped++; throw; }
            return new Drawing(new(), 0, 0, true);
        };
        var s = Start(); Open("aciliyor");
        while (Volatile.Read(ref reads) == 0) Thread.Sleep(5);
        s.Cancel();
        Assert.Equal("bos", Json(s.Status()).GetProperty("durum").GetString());
        Sample(); Open("hazir"); // eskisi bitmeden de istenebilir
        Assert.Equal(1, stopped); Assert.False(s.Busy);
        source.OnRead = _ => throw new Exception("yeniden okundu");
        Assert.Equal(2, Open("hazir").GetProperty("isler").GetArrayLength() - 1);
        s.Cancel(); // açık dosyaya dokunmaz
        Assert.Equal("hazir", Json(s.Status()).GetProperty("durum").GetString());
    }

    [Fact]
    public void Birkac_dosya_birlikte_acilir_ayni_ruloya_dizilir_acilamayan_soylenir()
    {
        source.Files = new() { new("a.cdr", "ÖRNEK A - FOLYO", DateTime.Today), new("bozuk.cdr", "BOZUK", DateTime.Today), new("b.cdr", "ÖRNEK B - 5 ADET", DateTime.Today) };
        var reads = new List<string>();
        source.OnReadPath = p =>
        {
            reads.Add(p);
            if (p == "bozuk.cdr") throw new InvalidOperationException("açılmadı");
            return p == "a.cdr" ? new Drawing(new() { G("S1 Grup 01", 60, 40, "a") }, 0, 0, true)
                : new Drawing(new() { G("S1 Grup 01", 60, 40, "b") with { Box = new(0, 0, 60, 40) } }, 0, 0, true) { Notes = new() { new(1, new(0, 41, 30, 4), "4 ADET FOLYO") } };
        };
        var s = Start();
        var ids = Json(s.Files()).EnumerateArray().Select(f => f.GetProperty("id").GetString()!).ToList();
        JsonElement Wait(string until) { for (int i = 0; i < 400; i++) { var x = Json(s.Status()); if (x.GetProperty("durum").GetString() == until) return x; Thread.Sleep(10); } throw new TimeoutException(); }
        Assert.Contains("bir iş seç", s.Open(new List<string>()));
        Assert.Null(s.Open(ids));
        var d = Wait("hazir");
        Assert.Equal("BOZUK", Assert.Single(d.GetProperty("acilmayan").EnumerateArray()).GetProperty("ad").GetString());
        // Dosya adındaki malzeme ve toplam adet ekrana gider.
        Assert.Equal(new (string, string?, int?)[] { ("ÖRNEK A - FOLYO", "FOLYO", null), ("ÖRNEK B - 5 ADET", null, (int?)5) }, d.GetProperty("dosyalar").EnumerateArray().Select(f => (f.GetProperty("ad").GetString()!, f.GetProperty("malzeme").GetString(), f.GetProperty("adet").ValueKind == JsonValueKind.Null ? (int?)null : f.GetProperty("adet").GetInt32())));
        var jobs = d.GetProperty("isler").EnumerateArray().ToList();
        Assert.Equal(new[] { ("i1", 0, 1, false), ("d2i1", 1, 4, true) }, jobs.Select(j => (j.GetProperty("id").GetString()!, j.GetProperty("dosya").GetInt32(), j.GetProperty("adet").GetInt32(), j.GetProperty("adetli").GetBoolean())));
        Assert.Equal("a", Encoding.UTF8.GetString(s.Find("i1")!.Image)); Assert.Equal("b", Encoding.UTF8.GetString(s.Find("d2i1")!.Image));

        // 137'lik folyoya 2 tane yan yana: 5 parça tek ruloda.
        var r = Json(s.Arrange(new() { ["i1"] = "FOLYO", ["d2i1"] = "FOLYO" }, true));
        var roll = Assert.Single(Assert.Single(r.GetProperty("malzemeler").EnumerateArray()).GetProperty("rulolar").EnumerateArray());
        Assert.Equal(5, roll.GetProperty("sayfalar").EnumerateArray().Sum(p => p.GetProperty("parcalar").GetArrayLength()));
        Assert.StartsWith("TOPLU 2 iş", Path.GetFileName(r.GetProperty("klasor").GetString()));
        string report = System.Net.WebUtility.HtmlDecode(File.ReadAllText(s.LastReport!));
        Assert.Contains("Hangi harf kimin?", report); Assert.Contains("B · S1 Grup 01", report); Assert.Contains("BOZUK açılamadı", report);
        for (int i = 0; i < 400 && s.Busy; i++) Thread.Sleep(10);

        // Açılmış dosya tek başına seçilince CorelDRAW'da yeniden açılmaz; kimliği yine kendi dosyasına göredir.
        reads.Clear();
        Assert.Null(s.Open(ids[2]));
        Assert.Equal("i1", Wait("hazir").GetProperty("isler")[0].GetProperty("id").GetString());
        Assert.Empty(reads);
        Assert.Null(s.Open(new[] { ids[1] }));
        Assert.Equal("açılmadı", Wait("hata").GetProperty("hata").GetString());
    }

    [Fact]
    public void Ayni_gorunen_isler_bir_kez_sorulur_farkli_gorunen_ayri_sorulur()
    {
        Sample(); Start();
        var jobs = Open("hazir").GetProperty("isler");
        Assert.Equal(new[] { 2, 1, 1 }, jobs.EnumerateArray().Select(j => j.GetProperty("adet").GetInt32()));
    }

    [Fact]
    public void Malzemesi_belli_olmayan_is_varken_kaydedilmez()
    {
        Sample(); var s = Start(); Open("hazir");
        // i2 "bilmiyorum", i3 hiç cevaplanmamış, silinmiş malzeme de cevapsız sayılır.
        foreach (var answers in new Dictionary<string, string>[] { new() { ["i1"] = "FOLYO", ["i2"] = "?" }, new() { ["i1"] = "FOLYO", ["i2"] = "ESKI", ["i3"] = "FOLYO" } })
        {
            Assert.NotEqual(0, Json(s.Arrange(answers, false)).GetProperty("sorulacak").GetArrayLength());
            Assert.Contains("belli olmayan", Json(s.Arrange(answers, true)).GetProperty("hata").GetString());
        }
        Assert.False(Directory.Exists(Path.Combine(dir, "cikti")));
    }

    [Fact]
    public void Kaydedilen_liste_ve_rapor_butun_isleri_tasir()
    {
        Sample(); var s = Start(); Open("hazir");
        var r = Json(s.Arrange(new() { ["i1"] = "FOLYO", ["i2"] = "-", ["i3"] = "BRANDA" }, true));
        string folder = r.GetProperty("klasor").GetString()!;
        string[] csv = File.ReadAllLines(Path.Combine(folder, "isler.csv"));
        Assert.Equal("S1 Grup 01;Folyo;20,00;8,00;1;;", csv[1]);
        Assert.Equal("S1 Grup 03;-;20,00;8,00;1;;", csv[3]);
        Assert.Equal(5, csv.Length);
        int pieces = r.GetProperty("malzemeler").EnumerateArray().SelectMany(m => m.GetProperty("rulolar").EnumerateArray())
            .SelectMany(l => l.GetProperty("sayfalar").EnumerateArray()).Sum(p => p.GetProperty("parcalar").GetArrayLength());
        Assert.Equal(3, pieces);
        // Grup dışında kalanlar sessizce kaybolmaz.
        Assert.Contains("Dosyada 5 küçük nesne", System.Net.WebUtility.HtmlDecode(File.ReadAllText(s.LastReport!)));
    }

    [Fact]
    public void Bosluk_bu_dizilim_icin_degisir_ayar_degismez()
    {
        source.OnRead = _ => new Drawing(new() { G("a", 45, 50, "a") }, 0, 0, true);
        var s = Start(); Open("hazir");
        (double Gap, double Metre) Run(double? gap)
        {
            var m = Json(s.Arrange(new() { ["i1"] = "FOLYO" }, false, new() { ["i1"] = 6 }, null, gap == null ? null : new() { ["FOLYO"] = gap.Value })).GetProperty("malzemeler")[0];
            return (m.GetProperty("bosluk").GetDouble(), Math.Round(m.GetProperty("rulolar")[0].GetProperty("metre").GetDouble(), 3));
        }
        Assert.Equal((0, 1), Run(0));      // 135 cm'ye 3 tane 45 ancak dip dibe sığar
        Assert.Equal(2.5, Run(2.5).Gap); Assert.True(Run(2.5).Metre > 1.3);
        Assert.Equal(1, Run(null).Gap);
        foreach (double bad in new[] { -1, 11, double.NaN })
            Assert.True(Json(s.Arrange(new() { ["i1"] = "FOLYO" }, false, null, null, new() { ["FOLYO"] = bad })).TryGetProperty("hata", out _));
    }

    [Fact]
    public void Unutulan_sifre_ayarlar_dosyasi_silinince_sifirlanir_malzemeler_kalir()
    {
        string d = Path.Combine(dir, "sifre");
        Assert.Empty(new Settings(d).Save(new("x", "4321", new() { Mat(null, "Folyo", 105, 137) }), checkFolder: false));
        Assert.True(new Settings(d).PinMatches("4321")); Assert.False(new Settings(d).PinMatches("1234"));
        File.Delete(Path.Combine(d, "ayarlar.json"));
        var s = new Settings(d);
        Assert.False(s.HasPin); Assert.False(s.Ready); Assert.True(s.PinMatches(null));
        Assert.Equal(new[] { 105d, 137d }, s.Read().Malzemeler.Single().Enler);
        Assert.Empty(s.Save(s.Read() with { Klasor = "x", YeniSifre = "1111" }, checkFolder: false));
        Assert.True(new Settings(d).PinMatches("1111"));
    }

    [Fact]
    public void Eski_surumun_1_cm_boslugu_bir_kez_sifirlanir()
    {
        string d = Path.Combine(dir, "eski"); Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "ayarlar.json"), "{\"Folder\":\"x\",\"Pin\":null}");
        File.WriteAllText(Path.Combine(d, "kurallar.json"), "{\"malzemeler\":[{\"kod\":\"A\",\"boslukCm\":1,\"rulolar\":[{\"enCm\":137,\"m2Fiyati\":5}]},{\"kod\":\"B\",\"boslukCm\":2,\"rulolar\":[{\"enCm\":137}]}]}");
        var s = new Settings(d);
        Assert.Equal(new[] { 0d, 2d }, s.Materials.Select(m => m.GapCm));
        Assert.Equal(5, s.Materials[0].Rolls[0].PricePerM2);
        var f = s.Read();
        Assert.Empty(s.Save(f with { YeniSifre = "1234", Malzemeler = f.Malzemeler.Select(m => m with { Bosluk = 1 }).ToList() }, checkFolder: false));
        Assert.Equal(new[] { 1d, 1d }, new Settings(d).Materials.Select(m => m.GapCm)); // sonradan elle yazılan 1 korunur
    }

    [Fact]
    public void Baski_dosyasi_yapilamazsa_soylenir_dizilim_yine_kaydedilir()
    {
        Sample(); var s = Start(); Open("hazir");
        var r = Json(s.Arrange(new() { ["i1"] = "FOLYO", ["i2"] = "-", ["i3"] = "-" }, true));
        for (int i = 0; i < 400 && s.Busy; i++) Thread.Sleep(10);
        var b = Json(s.Status()).GetProperty("baski");
        Assert.Equal(("hata", "taklit"), (b.GetProperty("durum").GetString(), b.GetProperty("hata").GetString()));
        Assert.True(File.Exists(Path.Combine(r.GetProperty("klasor").GetString()!, "rapor.html")));
        Assert.Empty(Directory.GetFiles(r.GetProperty("klasor").GetString()!, "*.tif*"));
        Open("hazir"); // sonra başka dosya açılabilir
    }

    [Fact]
    public void Nottan_okunan_malzeme_ve_adet_onerilir_montaj_fotografi_basilmaz()
    {
        source.OnRead = _ => new Drawing(new()
        {
            G("a", 50, 92, "liste") with { Box = new(0, 0, 50, 92) },
            G("b", 62, 35, "foto") with { Box = new(100, 0, 62, 35), PhotoOnly = true },
            G("c", 62, 35, "foto2") with { Box = new(200, 0, 62, 35) }
        }, 0, 0, true) { Notes = new() { new(1, new(0, 93, 40, 4), "2 ADET FOLYO BASKI + KUŞGÖZÜ"), new(1, new(500, 0, 40, 4), "BRANDA 300X100") } };
        var s = Start();
        var d = Open("hazir");
        var jobs = d.GetProperty("isler").EnumerateArray().ToList();
        Assert.Equal(new[] { "FOLYO", "-", null }, jobs.Select(j => j.GetProperty("oneri").GetString()));
        Assert.Equal(2, jobs[0].GetProperty("adet").GetInt32());
        Assert.Equal("BRANDA 300X100", d.GetProperty("uyarilar")[0].GetString());

        var r = Json(s.Arrange(new() { ["i1"] = "FOLYO", ["i2"] = "-", ["i3"] = "BRANDA" }, true, new() { ["i3"] = 3 }));
        string[] csv = File.ReadAllLines(Path.Combine(r.GetProperty("klasor").GetString()!, "isler.csv"));
        Assert.Equal(new[] { "a;Folyo;50,00;92,00;2;;", "b;-;62,00;35,00;1;;", "c;Branda;62,00;35,00;3;;" }, csv.Skip(1));
        string report = System.Net.WebUtility.HtmlDecode(File.ReadAllText(s.LastReport!));
        Assert.Contains("KUŞGÖZÜ", report); Assert.Contains("listeye girmemiş olabilir: BRANDA 300X100", report);
        Assert.True(Json(s.Arrange(new() { ["i1"] = "FOLYO", ["i2"] = "-", ["i3"] = "-" }, true, new() { ["i1"] = 0 })).TryGetProperty("hata", out _));
    }

    [Fact]
    public void Acilamayan_dosya_hata_verir_ve_sonraki_dosya_acilir()
    {
        source.OnRead = _ => throw new InvalidOperationException("bozuk"); Start();
        Assert.Equal("bozuk", Open("hata").GetProperty("hata").GetString());
        Sample();
        SpinWait.SpinUntil(() => Json(station!.Files()).GetArrayLength() == 1, 100);
        Thread.Sleep(50);
        Open("hazir");
    }

    [Fact]
    public void Cevap_vermeyen_CorelDRAW_zaman_asimina_ugrar_ve_gec_gelen_sonuc_yok_sayilir()
    {
        using var release = new ManualResetEventSlim();
        source.OnRead = _ => { release.Wait(); return new Drawing(new() { G("a", 1, 1, "a") }, 0, 0, true); };
        Start(TimeSpan.FromMilliseconds(100));
        Assert.Contains("cevap vermiyor", Open("hata").GetProperty("hata").GetString());
        string id = Json(station!.Files())[0].GetProperty("id").GetString()!;
        Assert.Contains("Biraz bekle", station.Open(id));
        release.Set(); Thread.Sleep(100);
        Assert.Equal("hata", Json(station.Status()).GetProperty("durum").GetString());
    }

    [Fact]
    public void Grupsuz_dosya_operatore_bos_liste_gostermez()
    {
        source.OnRead = _ => new Drawing(new(), 7, 0, true); Start();
        Assert.Contains("7 küçük nesne", Open("hata").GetProperty("hata").GetString());
    }

    [Fact]
    public void Ayarlar_sifreyle_korunur_hatali_ayar_yazilmaz_elle_eklenen_fiyat_kaybolmaz()
    {
        string d = Path.Combine(dir, "a2"), rules = Path.Combine(d, "kurallar.json");
        var s = new Settings(d);
        Assert.False(s.Ready); Assert.True(s.PinMatches(null));
        Assert.NotEmpty(s.Save(new(dir, null, new() { Mat(null, "Folyo", 137) })));          // şifre yok, klasör yok
        Assert.False(File.Exists(rules));
        Directory.CreateDirectory(dir);
        Assert.Empty(s.Save(new($"\"{dir}\"", "4321", new() { Mat(null, "Folyo", 137, 105), Mat(null, "Mesh") })));
        Assert.True(s.Ready); Assert.True(s.PinMatches("4321")); Assert.False(s.PinMatches("1111")); Assert.False(s.PinMatches(null));
        // Rastgele özetin onaltılık yazısında 4321 tesadüfen geçebilir; şifre tek başına aranır.
        Assert.DoesNotMatch("(?<![0-9A-Fa-f])4321(?![0-9A-Fa-f])", File.ReadAllText(Path.Combine(d, "ayarlar.json")));
        Assert.Equal("Folyo", Assert.Single(s.Materials).Name);                               // eni boş olan gösterilmez

        File.WriteAllText(rules, File.ReadAllText(rules).Replace("\"enCm\": 137,", "\"enCm\": 137, \"m2Fiyati\": 90,"));
        s = new Settings(d);
        var f = s.Read();
        Assert.Empty(s.Save(f with { Malzemeler = f.Malzemeler.Select(m => m with { Bosluk = 2 }).ToList() }));
        var folyo = Assert.Single(new Settings(d).Materials);
        Assert.Equal(2, folyo.GapCm);
        Assert.Equal(90, folyo.Rolls.Single(r => r.WidthCm == 137).PricePerM2);
        Assert.NotEmpty(s.Save(f with { Malzemeler = new() { Mat(null, "Folyo", 5) } }));
        Assert.True(s.PinMatches("4321"));
    }

    [Fact]
    public void Klasorde_yedekler_gosterilmez_yeni_dosya_ustte()
    {
        Directory.CreateDirectory(Path.Combine(dir, "alt"));
        void F(string n, int days) { string p = Path.Combine(dir, n); File.WriteAllText(p, ""); File.SetLastWriteTime(p, DateTime.Now.AddDays(-days)); }
        F("eski.cdr", 3); F(Path.Combine("alt", "yeni.cdr"), 0); F("Backup_of_yeni.cdr", 0); F("not.txt", 0);
        Assert.Equal(new[] { "yeni", "eski" }, CdrFiles.List(dir).Select(f => f.Name));
        Assert.Empty(CdrFiles.List(Path.Combine(dir, "yok")));
    }
}
