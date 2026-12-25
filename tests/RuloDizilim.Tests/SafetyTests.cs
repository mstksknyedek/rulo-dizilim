using static RuloDizilim.Tests.Make;

namespace RuloDizilim.Tests;

/// <summary>Hatalı giriş çıktıyı durdurur; denetleyici bozulmuş dizilimi gerçekten yakalar.</summary>
public class SafetyTests
{
    [Fact]
    public void Hatali_girisler_ciktiyi_durdurur()
    {
        var m = Material(1, 152);
        void Bad(string part, params Job[] jobs)
        {
            var r = Optimizer.Run(jobs, new[] { m });
            Assert.False(r.Ok);
            Assert.Contains(r.Errors, e => e.Contains(part));
            Assert.Empty(r.Materials);
        }
        Bad("malzeme atanmamış", Job(10, 10, set: j => j.MaterialId = ""));
        Bad("tanımlı değil", Job(10, 10, set: j => j.MaterialId = "yok"));
        Bad("ölçü geçersiz", Job(0, 10));
        Bad("ölçü geçersiz", Job(double.NaN, 10));
        Bad("adet", Job(10, 10, 0));
        Bad("birden fazla işte", Job(10, 10), Job(20, 20));
        Bad("hiçbir ruloya", Job(200, 200, set: j => j.AllowSplit = false));
        Bad("hiçbir ruloya", Job(400, 50, set: j => { j.VerticalSeamsCm = new() { 10 }; j.AllowRotation = false; }));
    }

    [Fact]
    public void Tek_ene_sigmayan_karisim_iki_enle_cozulur()
    {
        var m = Material(1, 105, 160);
        m.MaxPieceLengthCm = 500;
        // Bölünemeyen 155'lik iş yalnızca 160'a girer.
        var r = Run(m, Job(155, 200, set: j => j.AllowSplit = false), Job(50, 50, 40, "k"));
        Assert.DoesNotContain(r.Candidates, c => !c.Mixed && c.Rolls[0].Roll.WidthCm == 105);
    }

    [Fact]
    public void Supheli_olcu_uyarisi()
    {
        var r = Optimizer.Run(new[] { Job(119.7, 80) }, new[] { Material(1, 152) });
        Assert.True(r.Ok);
        Assert.Contains("119,7", Assert.Single(r.Warnings));
    }

    public static TheoryData<string> Faults => new() { "kayip", "cakisma", "tasma", "bindirme", "yon", "sira", "kopya", "kesilemez" };

    [Theory, MemberData(nameof(Faults))]
    public void Denetleyici_bozulmayi_yakalar(string fault)
    {
        var m = Material(1, 152); m.AllowRotation = false;
        var jobs = new[] { Job(400, 100), Job(40, 30, 20, "k") };
        var c = Run(m, jobs).Recommended;
        Assert.Empty(LayoutValidator.CheckCandidate(jobs, m, c));
        var l = c.Rolls[0];
        var panels = l.PanelsOf();
        var small = l.Placements.Where(p => p.Piece.Job.Id == "k").ToList();
        switch (fault)
        {
            case "kayip": l.Placements.Remove(small[3]); break;
            case "cakisma": small[3].X = small[4].X; small[3].Y = small[4].Y + 500; break;
            case "tasma": small[3].X = Units.FromCm(140); break;
            case "bindirme": panels[0].Piece.CropW -= 100; break;
            case "yon": panels[1].Rotated = true; break;
            case "sira": (panels[1].Piece.Column, panels[2].Piece.Column) = (panels[2].Piece.Column, panels[1].Piece.Column); break;
            case "kopya": small[3].Piece.Copy = small[4].Piece.Copy; break;
            case "kesilemez":
                // Fırıldak dizilimi: çakışma yok ama ilk kesim mutlaka bir işin içinden geçer.
                var w = new[] { Job(70, 40, id: "a"), Job(40, 70, id: "b"), Job(70, 40, id: "c"), Job(40, 70, id: "d") };
                var x = Run(m, w).Recommended; var r = x.Rolls[0];
                var at = new[] { (0, 0), (71, 0), (41, 71), (0, 41) };
                for (int i = 0; i < 4; i++) { var p = r.PanelsOf(w[i].Id)[0]; p.X = Units.FromCm(at[i].Item1); p.Y = Units.FromCm(at[i].Item2); }
                r.PackedLength = Units.FromCm(111);
                r.Sheets.Clear(); r.Sheets.Add(new Sheet { Length = r.PackedLength });
                Assert.Contains(LayoutValidator.CheckCandidate(w, m, x), e => e.Contains("boydan boya"));
                return;
        }
        Assert.NotEmpty(LayoutValidator.CheckCandidate(jobs, m, c));
    }
}
