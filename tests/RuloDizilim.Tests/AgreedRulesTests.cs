using static RuloDizilim.Tests.Make;

namespace RuloDizilim.Tests;

/// <summary>Atölye sahibiyle konuşulan kurallar ve o konuşmadaki sayılı örnekler.</summary>
public class AgreedRulesTests
{
    [Fact]
    public void Dort_vitrin_ornegi_152_rulo_oneriliyor()
    {
        var r = Run(Material(1, 105, 152, 160), Job(73, 120, 4));
        Assert.Equal(152, r.Recommended.Rolls[0].Roll.WidthCm);
        Assert.Equal(241, r.At(152).LengthCm); Assert.Equal(4.3, r.At(152).Areas.WastePercent, 1);
        Assert.Equal(241, r.At(160).LengthCm); Assert.Equal(9.1, r.At(160).Areas.WastePercent, 1);
        Assert.Equal(483, r.At(105).LengthCm); Assert.Equal(30.9, r.At(105).Areas.WastePercent, 1);
    }

    [Fact]
    public void Yan_yana_bolmede_soldaki_parca_sagindan_uzun()
    {
        var m = Material(0, 152); m.AllowRotation = false;
        var p = Run(m, Job(400, 250)).At(152).PanelsOf().Select(x => x.Piece).ToList();
        Assert.Equal(new[] { 0, 148.5, 297 }, p.Select(x => Cm(x.CropX)));
        Assert.Equal(new[] { 150.0, 150, 103 }, p.Select(x => Cm(x.CropW)));
        Assert.Equal(1.5, Cm(p[0].CropX + p[0].CropW - p[1].CropX));
        Assert.Equal(400, Cm(p[2].CropX + p[2].CropW)); // en sağdakinde fazlalık yok
    }

    [Fact]
    public void Ust_uste_bolmede_alttaki_parca_ustunden_uzun()
    {
        var l = Run(Material(0, 152), Job(400, 250, set: j => j.SplitDirection = SplitDirection.Stacked)).At(152);
        var p = l.PanelsOf().Select(x => x.Piece).ToList();
        Assert.Equal(new[] { 0, 148.5 }, p.Select(x => Cm(x.CropY)));
        Assert.Equal(new[] { 150, 101.5 }, p.Select(x => Cm(x.CropH)));
        Assert.Equal(800, l.LengthCm);
    }

    [Fact]
    public void Kalan_parca_sola_alinsa_da_soldaki_uzun_kalir()
    {
        var m = Material(0, 152); m.AllowRotation = false;
        var p = Run(m, Job(400, 250, set: j => j.RemainderAtStart = true)).At(152).PanelsOf().Select(x => x.Piece).ToList();
        Assert.Equal(new[] { 103.0, 150, 150 }, p.Select(x => Cm(x.CropW)));
        Assert.Equal(1.5, Cm(p[0].CropX + p[0].CropW - p[1].CropX));
    }

    [Fact]
    public void Kalan_parca_30_cmden_dar_olmaz()
    {
        var m = Material(0, 152); m.AllowRotation = false;
        var p = Run(m, Job(310, 200)).At(152).PanelsOf();
        Assert.Equal(new[] { 150.0, 133, 30 }, p.Select(x => Cm(x.Piece.CropW)));
    }

    [Fact]
    public void Esit_parca_istenirse_esit_bolunur()
    {
        var m = Material(0, 152); m.AllowRotation = false;
        var w = Run(m, Job(400, 250, set: j => j.SplitPolicy = SplitPolicy.Equal)).At(152).PanelsOf().Select(x => x.Piece.CropW).ToList();
        Assert.Equal(3, w.Count);
        Assert.True(w.Max() - w.Min() <= 1);
        Assert.Equal(403, Cm(w.Sum()));
    }

    [Fact]
    public void Rulo_eni_bolmeyle_birlikte_secilir()
    {
        var m = Material(0, 137, 152); m.AllowRotation = false;
        var r = Run(m, Job(400, 250));
        Assert.Equal(137, r.Recommended.Rolls[0].Roll.WidthCm);
        Assert.Equal(2.7, r.At(137).Areas.WastePercent, 1);
        Assert.Equal(12.3, r.At(152).Areas.WastePercent, 1);
        Assert.Equal(3, r.Recommended.PanelCount);
    }

    [Fact]
    public void Kalan_parcanin_yanina_kucuk_isler_girer()
    {
        var m = Material(1, 152); m.AllowRotation = false;
        double alone = Run(m, Job(400, 250)).At(152).LengthCm;
        double with = Run(m, Job(400, 250), Job(45, 82, 3, "K")).At(152).LengthCm;
        Assert.Equal(alone, with);
    }

    [Fact]
    public void Iki_isin_dar_kalanlari_yan_yana_basilir()
    {
        var m = Material(1, 152); m.AllowRotation = false;
        // 220 → 150 + 71,5; iki kopyanın kalanı aynı şeride sığar: 4 yerine 3 şerit.
        Assert.Equal(3 * 200 + 2, Run(m, Job(220, 200, 2)).At(152).LengthCm);
    }

    [Fact]
    public void Elle_verilen_birlesim_yeri_kullanilir()
    {
        var m = Material(0, 152); m.AllowRotation = false; m.BleedCm = 0.5;
        var p = Run(m, Job(250, 100, set: j => j.VerticalSeamsCm = new() { 140 })).At(152).PanelsOf().Select(x => x.Piece).ToList();
        Assert.Equal(140.5, Cm(p[1].CropX)); // taşma dahil kenardan; net kenardan 140
        Assert.Equal(142, Cm(p[0].CropW));
    }

    [Fact]
    public void Malzemeler_ayni_ruloda_karismaz()
    {
        var a = Material(1, 152); var b = Material(1, 152); b.Id = "B"; b.Name = "Diğer";
        var r = Optimizer.Run(new[] { Job(50, 50, 3, "x"), Job(50, 50, 2, "y", j => j.MaterialId = "B") }, new[] { a, b });
        Assert.True(r.Ok);
        Assert.Equal(2, r.Materials.Count);
        foreach (var m in r.Materials)
            Assert.All(m.Recommended.Rolls.SelectMany(l => l.Placements), p => Assert.Equal(m.Material.Id, p.Piece.Job.MaterialId));
    }

    [Fact]
    public void Fiyat_varsa_en_ucuz_onerilir()
    {
        var m = Material(1, 152, 160);
        m.Rolls[0].PricePerM2 = 100; m.Rolls[1].PricePerM2 = 50;
        Assert.Equal(160, Run(m, Job(73, 120, 4)).Recommended.Rolls[0].Roll.WidthCm);
    }

    [Fact]
    public void Stokta_yetmeyen_rulo_one_cikmaz()
    {
        var m = Material(1, 152, 160);
        m.Rolls[0].AvailableLengthCm = 200;
        var r = Run(m, Job(73, 120, 4));
        Assert.Equal(160, r.Recommended.Rolls[0].Roll.WidthCm);
        Assert.False(r.Candidates[1].StockSufficient);
    }

    [Fact]
    public void Dondurme_yasagi_ve_makine_payi_uygulanir()
    {
        var m = Material(1, 105); m.AllowRotation = false;
        m.Rolls[0].LeadStartCm = 10; m.Rolls[0].LeadEndCm = 5;
        var l = Run(m, Job(100, 60, 2)).At(105);
        Assert.All(l.Placements, p => Assert.False(p.Rotated));
        Assert.Equal(121 + 15, l.LengthCm);
    }

    [Fact]
    public void Sayfalar_islerin_ortasindan_bolunmez_ve_uzun_parca_bildirilir()
    {
        var r = Run(Material(1, 105), Job(100, 180, 5), Job(100, 620, 1, "uzun"));
        var l = r.At(105);
        Assert.Contains(l.Sheets, s => s.ExceedsTarget);
        Assert.All(l.Sheets.Where(s => !s.ExceedsTarget), s => Assert.True(Cm(s.Length) <= 500));
        Assert.NotEmpty(r.Notes);
    }

    [Fact]
    public void Fark_yuzde_10un_altindaysa_az_ek_yeri_one_gecer()
    {
        // 220 cm: 3 parça ve az malzeme; 320 cm: tek parça.
        var m = Material(1, 220, 320); m.FinishCm = 4;
        var jobs = new[] { Job(600, 280), Job(80, 200, 6, "bayrak") };
        var r = Run(m, jobs);
        Assert.Equal(0, r.Recommended.SeamCount);
        var cheapest = r.Candidates.OrderBy(c => c.TotalM2).First();
        Assert.True(cheapest.SeamCount > 0);
        Assert.InRange(r.Recommended.TotalM2 / cheapest.TotalM2, 1.0001, 1.0999);
        Assert.Contains(r.Notes, n => n.Contains("ek yeri daha az"));

        m.FewerSeamsMaxExtraPercent = 0;
        Assert.True(Run(m, jobs).Recommended.SeamCount > 0);
    }

    [Fact]
    public void Fark_yuzde_10u_gecerse_ucuz_olan_kalir()
    {
        // 105 cm'de 2 parça 5,25 m²; 320 cm'de tek parça 8 m² (%52 fazla).
        var m = Material(0, 105, 320); m.AllowRotation = false;
        var r = Run(m, Job(200, 250));
        Assert.Equal((105.0, 1), (r.Recommended.Rolls[0].Roll.WidthCm, r.Recommended.SeamCount));
        Assert.Equal(0, r.Candidates[1].SeamCount);
    }

    [Fact]
    public void Ayni_ruloda_az_ekli_yon_one_gecer()
    {
        // Yan yana 3 parça 7,5 m; üst üste 2 parça 8 m (%6,7 fazla).
        var r = Run(Material(0, 152), Job(400, 250));
        Assert.Equal(new[] { 1, 2 }, r.Candidates.Select(c => c.SeamCount));
        Assert.Equal(new[] { 800.0, 750 }, r.Candidates.Select(c => c.Rolls[0].LengthCm));
        // Atölye yönü seçerse ona uyulur.
        Assert.Equal(2, Run(Material(0, 152), Job(400, 250, set: j => j.SplitDirection = SplitDirection.SideBySide)).Recommended.SeamCount);
    }

    [Fact]
    public void Onerilen_rulo_elde_yoksa_secilen_ene_gore_dizilir()
    {
        var m = Material(0, 105, 137, 152);
        var jobs = new[] { Job(50, 92, 2, "a"), Job(120, 90, 2, "b"), Job(300, 200, 1, "c") };
        var r = Run(m, jobs);
        Assert.Equal(new[] { 105.0, 137, 152 }, r.ByWidth.Keys.OrderBy(w => w));
        var first = r.Suggested; Assert.Same(first, r.Recommended);
        foreach (double w in r.ByWidth.Keys.ToList())
        {
            Assert.True(r.Choose(w));
            Assert.Equal(w, Assert.Single(r.Recommended.Rolls).Roll.WidthCm);
            Assert.Same(first, r.Suggested);
            // Atölyede yalnızca o rulo varmış gibi çalıştırınca çıkan dizilimle aynı.
            var alone = Run(Material(0, w), jobs).Recommended;
            Assert.Equal((alone.SeamCount, Math.Round(alone.TotalM2, 3)), (r.Recommended.SeamCount, Math.Round(r.Recommended.TotalM2, 3)));
            Assert.Equal(jobs.Sum(j => j.Quantity), r.Recommended.Rolls[0].Placements.Count(p => p.Piece.PanelNo == 1));
        }
        Assert.False(r.Choose(160));
    }
}
