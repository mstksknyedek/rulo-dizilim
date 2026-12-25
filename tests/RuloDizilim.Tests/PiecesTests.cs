using RuloDizilim.Program;

namespace RuloDizilim.Tests;

/// <summary>Sayfada ne varsa bir insan gibi ayırma: gruplu, grupsuz, resim, tek başlık altında çok parça.</summary>
public class PiecesTests
{
    private static readonly Notes.Name[] Names = { new("FOLYO", "folyo"), new("BRANDA", "branda"), new("OWV", "one way") };

    private static Thing S(double x, double y, double w, double h, bool empty = false) => new(1, new(x, y, w, h), Kind.Shape, Empty: empty);
    private static Thing J(double x, double y, double w, double h) => new(1, new(x, y, w, h), Kind.Photo, Photo: true);
    private static Thing G(double x, double y, double w, double h, bool photo = false) => new(1, new(x, y, w, h), Kind.Group, Photo: photo);
    private static Thing T(double x, double y, double w, double h, string t) => new(1, new(x, y, w, h), Kind.Text, t);

    /// <summary>Her parça: ölçü, malzeme, adet, soruluyor mu ("?"), listede basılmayacak mı ("-").</summary>
    private static List<string> See(params Thing[] things) => See(out _, things);
    private static List<string> See(out Pieces.Result r, params Thing[] things)
    {
        var found = r = Pieces.Find(things, Names);
        var main = r.List.Where(p => !p.Leftover).ToList();
        var read = Notes.Read(main.Select(p => (things[p.Main].Page, p.Box)).ToList(), found.Notes.Select(i => new DrawnNote(things[i].Page, things[i].Box, things[i].Text)).ToList(), Names, main.Select(p => p.Photo).ToList()).Readings;
        return main.Select((p, i) => (p.Box, S: FormattableString.Invariant($"{p.Box.W:0.#}x{p.Box.H:0.#} {read[i].Material ?? "yok"} {read[i].Quantity}{(read[i].Problem != null || p.Doubt != null ? " ?" : "")}")))
            .Concat(r.List.Where(p => p.Leftover).Select(p => (p.Box, S: FormattableString.Invariant($"{p.Box.W:0.#}x{p.Box.H:0.#} -"))))
            .OrderByDescending(p => Math.Round(p.Box.Top)).ThenBy(p => p.Box.X).Select(p => p.S).ToList();
    }

    [Fact]
    public void Tek_buyuk_baslik_yan_yana_farkli_olculerdeki_butun_parcalara_gecer()
    {
        // Başlık yalnızca ilk iki parçanın üstünde duruyor; parçalar gruplu, renkli kare, oval ve resim.
        var row = new[] { G(0, 0, 50, 90), S(60, 40, 30, 50), G(100, 20, 70, 70), S(180, 60, 40, 30), J(230, 30, 45, 60), G(285, 50, 60, 40), S(355, 10, 20, 80), G(385, 60, 100, 30) };
        Assert.Equal(new[] { "50x90 FOLYO 1", "30x50 FOLYO 1", "70x70 FOLYO 1", "40x30 FOLYO 1", "45x60 FOLYO 1 ?", "60x40 FOLYO 1", "20x80 FOLYO 1", "100x30 FOLYO 1" },
            See(row.Append(T(0, 95, 90, 12, "FOLYO BASKI")).ToArray()));
        // Alt sıra da aynı başlığındır; ikinci başlıktan sonrası onundur.
        Assert.Equal(new[] { "50x90 FOLYO 1", "50x90 FOLYO 1", "40x40 FOLYO 1", "40x40 FOLYO 1", "80x30 BRANDA 1", "80x30 BRANDA 1" },
            See(T(0, 95, 40, 12, "FOLYO BASKI"), G(0, 0, 50, 90), G(60, 0, 50, 90), G(0, -50, 40, 40), S(50, -50, 40, 40), T(0, -75, 40, 12, "BRANDA BASKI"), G(0, -110, 80, 30), G(90, -110, 80, 30)));
        // Yan yana iki başlık: her biri kendi sağındakileri alır.
        Assert.Equal(new[] { "50x90 FOLYO 1", "50x90 FOLYO 1", "50x90 BRANDA 1", "50x90 BRANDA 1" },
            See(T(0, 95, 40, 12, "FOLYO"), G(0, 0, 50, 90), G(60, 0, 50, 90), T(130, 95, 40, 12, "BRANDA"), G(130, 0, 50, 90), G(190, 0, 50, 90)));
        // Ortalanmış başlığın solundakiler de listede; emin olunmadığı için sorulur.
        Assert.Equal(new[] { "50x90 FOLYO 1 ?", "50x90 FOLYO 1", "50x90 FOLYO 1" },
            See(T(75, 95, 50, 12, "FOLYO BASKI"), G(0, 0, 50, 90), G(60, 0, 50, 90), G(120, 0, 50, 90)));
        // Uzaktaki başlık: malzeme yalnızca ipucudur.
        Assert.Equal(new[] { "50x90 FOLYO 1 ?" }, See(T(0, 250, 90, 12, "FOLYO BASKI"), G(0, 0, 50, 90)));
    }

    [Fact]
    public void Adetler_baslikla_karsilastirilir()
    {
        var three = new[] { G(0, 0, 50, 90), G(60, 0, 50, 90), S(120, 0, 40, 90) };
        List<string> With(params Thing[] t) => See(three.Concat(t).ToArray());
        // Kendi üstünde yazan adet yalnızca o parçanındır.
        Assert.Equal(new[] { "50x90 FOLYO 5", "50x90 FOLYO 1", "40x90 FOLYO 12" }, With(T(0, 110, 90, 14, "FOLYO BASKI"), T(0, 92, 20, 5, "5 ADET"), T(120, 92, 20, 5, "12 ADET")));
        Assert.Equal(new[] { "50x90 FOLYO 1", "50x90 FOLYO 1", "40x90 FOLYO 1" }, With(T(0, 95, 90, 10, "3 ADET FOLYO")));
        // Ortak yazıdaki toplam, parçaların kendi adetleriyle tutmalı.
        Assert.Equal(new[] { "50x90 FOLYO 5", "50x90 FOLYO 1", "40x90 FOLYO 2" }, With(T(0, 110, 90, 14, "8 ADET FOLYO"), T(0, 92, 20, 5, "5 ADET"), T(120, 92, 20, 5, "2 ADET")));
        Assert.All(With(T(0, 110, 90, 14, "9 ADET FOLYO"), T(0, 92, 20, 5, "5 ADET"), T(120, 92, 20, 5, "2 ADET")), x => Assert.EndsWith("?", x));
        // Yazı yalnızca ilkinin üstünde ve parçalar farklı ölçüde: ilkinden 3 tane mi, her birinden 1 mi, sorulur.
        Assert.All(With(T(0, 95, 40, 10, "3 ADET FOLYO")), x => Assert.EndsWith("?", x));
        Assert.Equal(new[] { "50x90 FOLYO 4", "50x90 FOLYO 4", "40x90 FOLYO 4" }, With(T(0, 95, 55, 10, "FOLYO 4'ER ADET")));
        // 7 adet ama 3 parça: kimin kaç tane olduğu bilinemez, hepsi sorulur.
        Assert.All(With(T(0, 95, 160, 10, "7 ADET FOLYO")), x => Assert.EndsWith("?", x));
        // Yazı ilk eş parçanın üstünde: 6 değil 1'er tane, toplam 6.
        var six = Enumerable.Range(0, 6).Select(i => G(i * 30, 0, 25, 25)).Append(T(0, 27, 20, 5, "6 ADET FOLYO")).ToArray();
        Assert.All(See(six), x => Assert.Equal("25x25 FOLYO 1", x));
        // Yazı tek parçanınsa ve yanındakinin yazısı yoksa yanındaki sorulur.
        Assert.Equal(new[] { "25x25 FOLYO 6", "40x25 FOLYO 1 ?" }, See(G(0, 0, 25, 25), G(30, 0, 40, 25), T(0, 27, 20, 5, "6 ADET FOLYO")));
    }

    [Fact]
    public void Grupsuz_sekil_ve_resim_yazisi_varsa_istir_yoksa_yine_gosterilir()
    {
        // Yalnızca ölçülendirilmiş bir resim; renk verilmiş bir oval.
        Assert.Equal(new[] { "100x70 BRANDA 1", "60x60 FOLYO 2" }, See(T(0, 72, 60, 5, "BRANDA BASKI"), J(0, 0, 100, 70), T(200, 62, 50, 5, "2 ADET FOLYO"), S(200, 0, 60, 60)));
        // Yazısı olmayan fotoğraf ve şekil basılmaz ama gösterilir; boş çizgi ve kırıntı yalnızca sayılır.
        Assert.Equal(new[] { "62x35 -", "40x40 -" }, See(out var r, J(0, 100, 62, 35), S(0, 0, 40, 40), S(300, 0, 30, 30, empty: true), S(400, 0, 2, 2)));
        Assert.Equal(2, r.Dropped);
        Assert.Equal(new[] { "50x50 FOLYO 1 ?" }, See(T(0, 52, 40, 5, "FOLYO"), S(0, 0, 50, 50, empty: true)));
    }

    [Fact]
    public void Ust_uste_duran_grupsuz_nesneler_tek_istir()
    {
        // Zemin, resim, yazı ve bir grup: hepsi 200x70'in parçası.
        Assert.Equal(new[] { "200x70 BRANDA 1" }, See(out var r, T(0, 72, 110, 5, "1 ADET 200X70CM BRANDA + KUŞGÖZÜ"), S(0, 0, 200, 70), J(100, 10, 30, 30), T(90, 50, 40, 8, "95 TL"), T(10, 50, 60, 8, "1 ADET DÖNER 95 TL"), G(10, 10, 60, 30)));
        Assert.Equal(5, r.List.Single().Parts.Count + 1);
        // Grubun üstüne sonradan konmuş resim ve yazı da onunla basılır; kesim çizgisi basılmaz.
        Assert.Equal(new[] { "200x70 BRANDA 1" }, See(out r, T(0, 72, 110, 5, "BRANDA"), G(0, 0, 200, 70), J(100, 10, 30, 30), T(90, 50, 40, 8, "95 TL"), S(0, 0, 200, 70, empty: true)));
        Assert.Equal(new[] { 1, 2, 3 }, r.List.Single().Parts.Append(r.List.Single().Main).OrderBy(i => i));
        // Yanlarına taşan parça ölçüye katılır.
        Assert.Equal(new[] { "210x70 FOLYO 1" }, See(T(0, 72, 110, 5, "FOLYO"), S(0, 0, 200, 70), J(180, 10, 30, 30)));
    }

    [Fact]
    public void Montaj_fotografi_ve_sayfa_cercevesi_isi_yutmaz()
    {
        // Ölçüsü yazılı işin yanındaki fotoğraf sorulmaz, yalnızca gösterilir.
        Assert.Equal(new[] { "200x70 BRANDA 1", "62x35 -" }, See(S(500, -300, 200, 70), T(500, -229, 90, 5, "200X70CM BRANDA"), J(900, -300, 62, 35)));
        // Notsuz fotoğrafın üstündeki tasarım ayrı kalır.
        Assert.Equal(new[] { "300x200 -", "80x40 FOLYO 1" }, See(J(0, 0, 300, 200), G(100, 100, 80, 40), T(100, 142, 40, 5, "FOLYO")));
        // Bütün sayfayı saran zemin: içindeki işler ayrı ayrı alınır, zemin de gözden kaçmaz.
        Assert.Equal(new[] { "400x300 -", "80x40 FOLYO 3", "80x40 BRANDA 1" }, See(S(-20, -100, 400, 300), G(0, 100, 80, 40), T(0, 142, 40, 5, "3 ADET FOLYO"), S(0, 0, 80, 40), T(0, 42, 40, 5, "BRANDA")));
        Assert.Equal(new[] { "80x40 FOLYO 1", "80x40 FOLYO 1" }, See(T(0, 50, 60, 5, "FOLYO"), S(-5, -5, 190, 50, empty: true), G(0, 0, 80, 40), G(100, 0, 80, 40)));
    }

    [Fact]
    public void Baski_notu_ve_tasarim_yazisi_karismaz()
    {
        Assert.True(Notes.IsNote("5 ADET", Names)); Assert.True(Notes.IsNote("70x50 cm - 31 adet", Names)); Assert.True(Notes.IsNote("KIRMIZI FOLYO", Names)); Assert.True(Notes.IsNote("BASILMAYACAK", Names));
        Assert.False(Notes.IsNote("1 ADET DÖNER 95 TL", Names)); Assert.False(Notes.IsNote("ÖRNEK TUR", Names));
        // Not, işin üstüne basılmışsa tasarıma katılmaz ve sorulur.
        Assert.Equal(new[] { "100x70 FOLYO 2 ?" }, See(out var r, S(0, 0, 100, 70), T(20, 30, 40, 5, "2 ADET FOLYO")));
        Assert.Empty(r.List.Single().Parts);
        // Gruplanmamış büyük yazı baskının kendisi olabilir: sorulur. Başlıksızsa yalnızca gösterilir.
        Assert.Equal(new[] { "150x30 FOLYO 1 ?" }, See(T(0, 32, 60, 6, "FOLYO BASKI"), T(0, 0, 150, 30, "ÖRNEK TUR")));
        Assert.Equal(new[] { "150x30 -" }, See(T(0, 0, 150, 30, "ÖRNEK TUR")));
    }

    [Fact]
    public void Kalabalik_dosya_bekletmez_ve_hicbir_nesne_kaybolmaz()
    {
        // 40 başlık, her birinin altında 40 grupsuz parça; her parçanın üstünde bir de küçük resim.
        var all = new List<Thing>();
        for (int r = 0; r < 40; r++)
        {
            all.Add(T(0, -r * 100 + 52, 80, 8, r % 2 == 0 ? "FOLYO BASKI" : "BRANDA BASKI"));
            for (int c = 0; c < 40; c++) { all.Add(S(c * 60, -r * 100, 50, 50)); all.Add(J(c * 60 + 10, -r * 100 + 10, 20, 20)); }
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var seen = See(out var found, all.ToArray());
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 20);
        Assert.Equal(1600, seen.Count); Assert.Equal(0, found.Dropped);
        Assert.Equal(800, seen.Count(x => x == "50x50 FOLYO 1")); Assert.Equal(800, seen.Count(x => x == "50x50 BRANDA 1"));
    }

    [Fact]
    public void Dosya_adindaki_malzeme_ve_adet_okunur()
    {
        Assert.Equal((null, 31), Notes.FromFileName("ÖRNEK FİRMA - İSG LEVHALARI - 70X50 - 31 ADET C", Names));
        Assert.Equal(("FOLYO", null), Notes.FromFileName("ÖRNEK TUR - YAN YAZILAR FOLYO BASKI 2026,12,22", Names));
        Assert.Equal((null, null), Notes.FromFileName("kaju işleri yeniler", Names));
    }

    /// <summary>Atölyeden gelen gerçek bir düzen: üstte toplam ve malzeme, altında her levhanın kendi adedi.</summary>
    [Fact]
    public void Toplam_basligi_ve_altinda_ayri_adetler_dogru_dagilir()
    {
        var names = new Notes.Name[] { new("FOLYO", "folyo"), new("BRANDA", "branda") };
        var things = new List<Thing> { new(1, new Box(0, 86, 291, 12), Kind.Text, "31 ADET - 70X50 - 3MM DEKOTA ÜZERİ FOLYO BASKI") };
        int[] counts = { 1, 8, 15, 7 };
        for (int k = 0; k < 4; k++)
        {
            things.Add(new Thing(1, new Box(k * 73.7, 0, 70, 50), Kind.Group));
            things.Add(new Thing(1, new Box(k * 73.7 + 18, 59, 34, 7.6), Kind.Text, counts[k] + " ADET"));
        }
        var r = Pieces.Find(things, names);
        Assert.Equal(4, r.List.Count);
        var read = Notes.Read(r.List.Select(p => (1, p.Box)).ToList(), r.Notes.Select(i => new DrawnNote(1, things[i].Box, things[i].Text)).ToList(), names);
        Assert.Equal(counts, read.Readings.Select(x => x.Quantity));
        Assert.All(read.Readings, x => { Assert.Equal("FOLYO", x.Material); Assert.Null(x.Problem); Assert.True(x.Counted); Assert.Equal(new[] { "3 mm dekota üzerine" }, Notes.After(x.Text)); });
        // Ekranda ortak başlık ile parçanın kendi adedi karışmaz.
        Assert.Equal(counts.Select(c => c + " ADET"), read.Readings.Select(x => x.Own));
        Assert.All(read.Readings, x => { Assert.Equal("31 ADET - 70X50 - 3MM DEKOTA ÜZERİ FOLYO BASKI", x.Shared); Assert.Equal(66.6, x.Top!.Value, 3); });
        Assert.Empty(read.Orphans);
    }
}
