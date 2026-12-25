using RuloDizilim.Cli;

namespace RuloDizilim.Tests;

public class InputTests
{
    private static readonly List<MaterialRule> Rules = InputFiles.ReadRules("""{"malzemeler":[{"kod":"OWV","ad":"One way vision","rulolar":[{"enCm":152}]},{"kod":"ISIK","ad":"Işıklı Folyo","rulolar":[{"enCm":127}]}]}""");

    [Fact]
    public void Excelden_gelen_turkce_liste_okunur()
    {
        var e = new List<string>();
        var jobs = InputFiles.ReadJobs("\uFEFFAd;Malzeme;En;Boy;Adet;Döndürme;Yön\r\nCam;one way vision;119,7;80.5;2;Hayır;Yan yana\r\n\r\nTabela;IŞIKLI FOLYO;300;60;;;\r\n", Rules, e);
        Assert.Empty(e);
        Assert.Equal(2, jobs.Count);
        Assert.Equal((119.7, 80.5, 2, "OWV"), (jobs[0].WidthCm, jobs[0].HeightCm, jobs[0].Quantity, jobs[0].MaterialId));
        Assert.False(jobs[0].AllowRotation);
        Assert.Equal(SplitDirection.SideBySide, jobs[0].SplitDirection);
        Assert.Equal(("ISIK", 1), (jobs[1].MaterialId, jobs[1].Quantity));
    }

    [Fact]
    public void Excelde_kaydedilen_makro_listesi_okunur()
    {
        // Makronun yazdığı biçim; Excel kaydedince kodlama değişir, açıklama ve boş satırlara noktalı virgül eklenir.
        string csv = "ad;malzeme;en;boy;adet;dondurme;yon;\r\nS1 Grup 01;Işıklı Folyo;400;250,5;1;;;\r\n"
                     + "# Kontrol: S1 Grup 01 dış çizgisiyle birlikte 400,30 x 250,80 cm;;;;;;\r\n;;;;;;\r\n";
        var turkish = Make.Turkish;
        foreach (var bytes in new[] { turkish.GetBytes(csv), System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray() })
        {
            var e = new List<string>();
            var job = Assert.Single(InputFiles.ReadJobs(InputFiles.Decode(bytes), Rules, e));
            Assert.Empty(e);
            Assert.Equal(("ISIK", 250.5), (job.MaterialId, job.HeightCm));
        }
    }

    [Fact]
    public void Basilmayacak_satir_atlanir_ama_bildirilir()
    {
        var e = new List<string>(); var skipped = new List<string>();
        var jobs = InputFiles.ReadJobs("ad;malzeme;en;boy\nLogo;-;9,77;2,21\nCam;OWV;50;50\nUnutulan;;10;10", Rules, e, skipped);
        Assert.Equal(new[] { "Cam", "Unutulan" }, jobs.Select(j => j.Name));
        Assert.Equal(new[] { "Logo" }, skipped);
        // Boş malzeme "basılmayacak" sayılmaz; çıktıyı durdurur.
        Assert.Contains(Optimizer.Run(jobs, Rules).Errors, x => x.Contains("Unutulan"));
    }

    [Theory]
    [InlineData("ad;malzeme;en;boy\nA;OWV;1.200,5;10", "ölçü okunamadı")]
    [InlineData("ad;malzeme;en;boy\nA;OWV;;10", "ölçü okunamadı")]
    [InlineData("ad;malzeme;en;boy;adet\nA;OWV;10;10;1,5", "adet okunamadı")]
    [InlineData("ad;malzeme;en;boy;dondurme\nA;OWV;10;10;belki", "geçersiz")]
    [InlineData("ad;malzeme;en;yukseklik\nA;OWV;10;10", "tanınmıyor")]
    [InlineData("ad;malzeme;en\nA;OWV;10", "eksik")]
    [InlineData("", "boş")]
    public void Belirsiz_satir_sessizce_gecilmez(string csv, string message)
    {
        var e = new List<string>();
        InputFiles.ReadJobs(csv, Rules, e);
        Assert.Contains(e, x => x.Contains(message));
    }

    [Fact]
    public void Yanlis_yazilan_kural_kabul_edilmez() =>
        Assert.Throws<System.Text.Json.JsonException>(() => InputFiles.ReadRules("""{"malzemeler":[{"kod":"A","bindirme":2}]}"""));

    [Fact]
    public void Rapor_ve_sonuc_yazilir_ozel_karakterler_kacirilir()
    {
        var job = new Job { Id = "1", Name = "<b>Cam & Çerçeve", MaterialId = "OWV", WidthCm = 400, HeightCm = 250 };
        var r = Optimizer.Run(new[] { job }, Rules);
        string html = HtmlReport.Write(r, new DateTime(2026, 1, 2));
        Assert.DoesNotContain("<b>Cam", html);
        Assert.Contains("Montaj şeması", html);
        using var doc = System.Text.Json.JsonDocument.Parse(ResultJson.Write(r));
        var panel = doc.RootElement.GetProperty("malzemeler")[0].GetProperty("secenekler")[0].GetProperty("rulolar")[0].GetProperty("parcalar")[0];
        Assert.Equal(1, panel.GetProperty("solCm").GetDouble()); // sol makine payı dahil
    }
}
