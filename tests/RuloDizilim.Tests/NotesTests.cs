using RuloDizilim.Program;

namespace RuloDizilim.Tests;

public class NotesTests
{
    private static readonly Notes.Name[] Names =
    {
        new("FOLYO", "folyo"), new("OWV", "one way"), new("OWV", "delikli folyo"), new("BRANDA", "branda"), new("MESH", "delikli branda"), new("KUMLAMA", "kumlama")
    };

    private static Reading One(string note, double w = 200, double h = 70) =>
        Notes.Read(new[] { (1, new Box(0, 0, w, h)) }, new[] { new DrawnNote(1, new Box(0, h + 1, 80, 5), note) }, Names).Readings[0];

    [Theory]
    [InlineData("1 ADET 200X70CM BRANDA + KUŞGÖZÜ", "BRANDA", 1)]
    [InlineData("2 ADET FOLYO BASKI", "FOLYO", 2)]
    [InlineData("TENTE PEÇESİ / AVRUPA BRANDA BASKI YAPILIP DEĞİŞTİRİLECEK", "BRANDA", 1)]
    [InlineData("DELİKLİ FOLYO 3 ad.", "OWV", 3)]          // uzun ad kısa adı bastırır
    [InlineData("Delikli Branda", "MESH", 1)]
    [InlineData("ONE-WAY 2 x 0,70 m", "OWV", 1)]
    [InlineData("kumlama 70*200", "KUMLAMA", 1)]            // yön ters yazılmış
    [InlineData("Folyo 2000x700 mm 4 TANE", "FOLYO", 4)]
    [InlineData("branda iptal", "-", 1)]
    [InlineData("500 ADET FOLYO", "FOLYO", 500)]
    [InlineData("1.500 adet folyo", "FOLYO", 1500)]
    [InlineData("2000 ADET FOLYO", "FOLYO", 2000)]
    [InlineData("DEKOTA", null, 1)]
    [InlineData("Folyo adet: 12", "FOLYO", 12)]
    [InlineData("FOLYO 5'er adet", "FOLYO", 5)]
    [InlineData("HER BİRİNDEN 4 ADET FOLYO", "FOLYO", 4)]
    public void Not_okunur(string text, string? material, int quantity)
    {
        var r = One(text);
        Assert.Null(r.Problem);
        Assert.Equal((material, quantity), (r.Material, r.Quantity));
    }

    [Theory]
    [InlineData("5mm dekota üzeri folyo baskı", "5 mm dekota üzerine")]
    [InlineData("70X50 CM 5 MM DEKOTAYA FOLYO 31 ADET", "5 mm dekota üzerine")]
    [InlineData("FOLYO BASKI DEKOTA 10 MM", "10 mm dekota üzerine")]
    [InlineData("50x70 cm dekota", "dekota üzerine")]                 // ölçü kalınlık sanılmaz
    [InlineData("3 mm Pleksiglas üzeri folyo + laminasyon", "3 mm pleksi üzerine, laminasyon")]
    [InlineData("4 MM ALÜMİNYUM KOMPOZİT", "4 mm kompozit üzerine")]
    [InlineData("CAM ÜZERİNE KUMLAMA", "cam üzerine")]
    [InlineData("CAM FOLYO", "")]                                      // yalnızca "cam" yetmez
    [InlineData("FOLYO, LAMİNASYONSUZ", "")]
    [InlineData("FOLYO LAMİNASYON YOK", "")]
    [InlineData("200X70CM BRANDA + KUŞGÖZÜ", "kuşgözü")]
    [InlineData("BRANDA KUŞGÖZSÜZ", "")]
    [InlineData("2 ADET FOLYO BASKI", "")]
    public void Baskidan_sonra_gerekenler_okunur(string text, string after) => Assert.Equal(after, string.Join(", ", Notes.After(text)));

    [Fact]
    public void Dekota_yazan_not_malzemeyi_ve_adedi_bozmaz()
    {
        var r = One("5 MM DEKOTA ÜZERİ FOLYO BASKI 70X50 31 ADET", 70, 50);
        Assert.Equal(("FOLYO", 31, null), (r.Material, r.Quantity, r.Problem));
        Assert.True(Notes.IsNote("5 mm dekota", Names));
        Assert.False(Notes.IsNote("DEKOTA TABELA İMALATI", Names)); // tasarımın kendi yazısı olabilir
    }

    [Fact]
    public void Basligin_altindaki_dekota_satiri_basligin_butun_islerine_gecer()
    {
        var boxes = Enumerable.Range(0, 4).Select(i => (1, new Box(i * 60, 0, 50, 70))).ToList();
        var r = Notes.Read(boxes, new[] { new DrawnNote(1, new Box(0, 80, 45, 5), "FOLYO BASKI"), new DrawnNote(1, new Box(0, 73, 45, 5), "5 MM DEKOTA ÜZERİ") }, Names);
        Assert.All(r.Readings, x => { Assert.Equal("FOLYO", x.Material); Assert.Null(x.Problem); Assert.Equal(new[] { "5 mm dekota üzerine" }, Notes.After(x.Text)); });
        Assert.Empty(r.Orphans);
    }

    [Fact]
    public void Isi_bulunamayan_dekota_yazisi_sessizce_kaybolmaz()
    {
        var r = Notes.Read(new[] { (1, new Box(0, 0, 50, 70)) }, new[] { new DrawnNote(1, new Box(0, 71, 40, 5), "FOLYO"), new DrawnNote(1, new Box(300, -90, 40, 5), "5 mm dekota") }, Names);
        Assert.Equal(new[] { "5 mm dekota" }, r.Orphans);
        // Tasarımın içindeyse not sayılır ama baskıda çıkmayacağı söylenir.
        Assert.Contains("baskıda çıkmaz", Notes.Read(new[] { (1, new Box(0, 0, 200, 100)) }, new[] { new DrawnNote(1, new Box(20, 40, 60, 5), "5 mm dekota üzeri") }, Names).Readings[0].Problem);
    }

    [Theory]
    [InlineData("FOLYO + BRANDA", "birden fazla malzeme")]
    [InlineData("180X70 BRANDA", "çizim 200×70")]
    [InlineData("2 ADET FOLYO 3 ADET", "kaç olduğu anlaşılmıyor")]
    [InlineData("FOLYO BİRKAÇ ADET", "kaç olduğu anlaşılmıyor")]
    public void Suphe_varsa_sorulur(string text, string? problem)
    {
        var r = One(text);
        if (problem != null) Assert.Contains(problem, r.Problem);
        else Assert.Equal(1, r.Quantity);
    }

    /// <summary>Atölyeden gelen örnek görsel; ölçüler görselden cm'ye çevrildi (200 cm = 874 piksel, Y yukarı).</summary>
    [Fact]
    public void Ornek_dosyada_her_not_kendi_isine_gider_fotograf_notsuz_kalir()
    {
        const double k = 200.0 / 874;
        static Box B(double x1, double y1, double x2, double y2) => new(x1 * k, (900 - y2) * k, (x2 - x1) * k, (y2 - y1) * k);
        var groups = new[] { (1, B(47, 147, 318, 300)), (1, B(342, 147, 1875, 300)), (1, B(406, 372, 1280, 677)), (1, B(1307, 371, 1527, 774)) };
        var notes = new[]
        {
            new DrawnNote(1, B(366, 85, 1850, 124), "TENTE PEÇESİ / AVRUPA BRANDA BASKI YAPILIP DEĞİŞTİRİLECEK"),
            new DrawnNote(1, B(404, 342, 893, 362), "1 ADET 200X70CM BRANDA + KUŞGÖZÜ"), new DrawnNote(1, B(1307, 351, 1465, 363), "2 ADET FOLYO BASKI")
        };
        var photos = new[] { true, false, false, false };
        var r = Notes.Read(groups, notes, Names, photos);
        Assert.Equal(new[] { (null, 1), ("BRANDA", 1), ("BRANDA", 1), ("FOLYO", 2) }, r.Readings.Select(x => (x.Material, x.Quantity)));
        Assert.All(r.Readings, x => Assert.Null(x.Problem));
        Assert.Empty(r.Orphans);

        // Tente gruplanmamışsa notu alttaki brandaya kaymaz; "işi bulunamadı" diye bildirilir.
        r = Notes.Read(groups.Where((_, i) => i != 1).ToArray(), notes, Names, photos.Where((_, i) => i != 1).ToArray());
        Assert.Equal("1 ADET 200X70CM BRANDA + KUŞGÖZÜ", r.Readings[1].Text);
        Assert.StartsWith("TENTE", Assert.Single(r.Orphans));
    }

    [Fact]
    public void Artan_parca_basilmayacak_olarak_gosterilir_notlari_etkilemez()
    {
        DrawnGroup G(string n, Box b) => new(n, b.W, b.H, System.Text.Encoding.UTF8.GetBytes(n), "image/png") { Box = b };
        var d = new Drawing(new() { G("a", new(0, 0, 50, 90)), G("foto", new(0, 0, 50, 80)) with { Leftover = true }, G("b", new(100, 0, 50, 90)) with { Doubt = "Gruplanmamış." } }, 0, 0, true)
        { Notes = new() { new(1, new(0, 91, 40, 4), "2 ADET FOLYO"), new(1, new(100, 91, 40, 4), "FOLYO") } };
        var (jobs, orphans) = PrintJob.Read(d, Names);
        Assert.Equal(new (string?, int, string?)[] { ("FOLYO", 2, null), ("FOLYO", 1, "Gruplanmamış."), ("-", 1, null) }, jobs.Select(j => (j.Reading.Material, j.Quantity, j.Reading.Problem)));
        Assert.Empty(orphans);
    }

    [Fact]
    public void Ortak_baslik_altindaki_parcalara_dagilir_adet_tutmazsa_sorulur()
    {
        (int, Box)[] G(int n) => Enumerable.Range(0, n).Select(i => (1, new Box(i * 30, 0, 20, 8))).ToArray();
        Reading[] R(int n, string t) => Notes.Read(G(n), new[] { new DrawnNote(1, new Box(0, 9, 200, 4), t) }, Names).Readings.ToArray();
        Assert.All(R(3, "3 ADET FOLYO"), r => Assert.Equal(("FOLYO", 1, null), (r.Material, r.Quantity, r.Problem)));
        Assert.All(R(3, "6 ADET FOLYO"), r => Assert.Contains("altında 3 parça", r.Problem));
        Assert.All(R(3, "FOLYO"), r => Assert.Null(r.Problem));
    }

    [Fact]
    public void Not_baska_grubu_asip_alttakine_baglanmaz_iki_satir_birlesir()
    {
        var groups = new[] { (1, new Box(0, 100, 100, 50)), (1, new Box(0, 40, 100, 58)), (2, new Box(0, 100, 100, 50)) };
        var r = Notes.Read(groups, new[] { new DrawnNote(1, new Box(0, 151, 60, 5), "FOLYO"), new DrawnNote(1, new Box(0, 158, 60, 5), "2 ADET") }, Names);
        Assert.Equal(("FOLYO", 2, "2 ADET / FOLYO"), (r.Readings[0].Material, r.Readings[0].Quantity, r.Readings[0].Text));
        Assert.Equal("FOLYO", r.Readings[1].Material); Assert.Contains("kendi yazısı yok", r.Readings[1].Problem); // yalnızca ipucu
        Assert.Equal(Reading.None, r.Readings[2]);
    }

    [Fact]
    public void Yalniz_malzeme_adi_kesim_yazisi_olabilir_not_sayilmaz()
    {
        Assert.True(Notes.LooksLikeNote("2 ADET FOLYO", Names));
        Assert.False(Notes.LooksLikeNote("AÇIK", Names));
        Assert.False(Notes.LooksLikeNote("KÖŞE BÜFE", Names));
    }
}
