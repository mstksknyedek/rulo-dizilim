using static RuloDizilim.Tests.Make;

namespace RuloDizilim.Tests;

/// <summary>Rastgele iş listelerinde denetleyici ve alan hesabı.</summary>
public class RandomizedTests
{
    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public void Rastgele_dosyalar(int block)
    {
        for (int seed = block * 1000; seed < block * 1000 + 60; seed++)
        {
            var r = new Random(seed);
            double[] stock = { 100, 105, 127, 137, 152, 160, 220, 320 };
            var m = Material(r.Next(3) * 0.5, stock.OrderBy(_ => r.Next()).Take(1 + r.Next(4)).ToArray());
            m.BleedCm = r.Next(2) * 0.3; m.FinishCm = r.Next(4) == 0 ? 4 : 0; m.OverlapCm = r.Next(3) == 0 ? 0 : 1 + r.NextDouble();
            m.AllowRotation = r.Next(4) > 0;
            if (r.Next(4) == 0) m.MaxPieceLengthCm = 300;
            if (r.Next(3) == 0) m.SplitPolicy = SplitPolicy.Equal;
            var jobs = Enumerable.Range(0, 1 + r.Next(15)).Select(i => Job(
                Math.Round(5 + r.NextDouble() * (r.Next(4) == 0 ? 600 : 110), 1), Math.Round(5 + r.NextDouble() * (r.Next(4) == 0 ? 500 : 110), 1),
                1 + r.Next(5), "J" + i, j => { j.RemainderAtStart = r.Next(4) == 0; if (r.Next(6) == 0) j.AllowRotation = false; })).ToArray();

            var res = Optimizer.Run(jobs, new[] { m }, new OptimizerOptions { Iterations = 60, Seed = seed });
            Assert.True(res.Ok, $"tohum {seed}: " + string.Join("\n", res.Errors));
            foreach (var l in res.Materials[0].Candidates.SelectMany(c => c.Rolls))
            {
                var a = l.Areas;
                Assert.Equal(a.TotalM2, a.NetM2 + a.BleedAndFinishM2 + a.OverlapM2 + a.CutGapM2 + a.MachineMarginM2 + a.PlacementLossM2, 1e-6);
                Assert.True(a.PlacementLossM2 >= -1e-9, $"tohum {seed}: yerleşim kaybı {a.PlacementLossM2}");
            }
        }
    }

    [Fact]
    public void Ayni_girdi_ayni_sonuc()
    {
        var jobs = Enumerable.Range(0, 12).Select(i => Job(20 + i * 7, 90 - i * 4, 2, "J" + i)).ToArray();
        string Dump() => string.Join("|", Run(Material(1, 137, 152), jobs).Candidates.SelectMany(c => c.Rolls).SelectMany(l => l.Placements)
            .Select(p => $"{p.Piece.Label},{p.X},{p.Y},{p.Rotated}"));
        Assert.Equal(Dump(), Dump());
    }
}
