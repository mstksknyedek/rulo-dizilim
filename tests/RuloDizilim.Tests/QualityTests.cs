using System.Diagnostics;
using Xunit.Abstractions;
using static RuloDizilim.Tests.Make;

namespace RuloDizilim.Tests;

public class QualityTests
{
    private readonly ITestOutputHelper _out;
    public QualityTests(ITestOutputHelper o) => _out = o;

    /// <summary>150×600 cm'lik alan rastgele kesimlerle parçalanır; yani firesiz çözüm vardır. Ne kadar yaklaşıyoruz?</summary>
    [Theory, InlineData(12, 8), InlineData(25, 7), InlineData(50, 6)]
    public void Firesiz_cozumu_bilinen_ornekler(int pieces, double maxAverageGapPercent)
    {
        double sum = 0, worst = 0; var clock = Stopwatch.StartNew();
        for (int seed = 0; seed < 8; seed++)
        {
            var r = new Random(seed);
            var parts = new List<(double W, double H)> { (150, 600) };
            while (parts.Count < pieces)
            {
                var p = parts.OrderByDescending(x => x.W * x.H).First();
                parts.Remove(p);
                double t = 0.3 + 0.4 * r.NextDouble();
                if (p.H > p.W) { double c = Math.Round(p.H * t); parts.Add((p.W, c)); parts.Add((p.W, p.H - c)); }
                else { double c = Math.Round(p.W * t); parts.Add((c, p.H)); parts.Add((p.W - c, p.H)); }
            }
            var jobs = parts.Select((p, i) => Job(p.W, p.H, 1, "J" + i)).ToArray();
            double gap = 100 * (Run(Material(0, 152), jobs).At(152).LengthCm / 600 - 1);
            sum += gap; worst = Math.Max(worst, gap);
        }
        _out.WriteLine($"{pieces} parça: ortalama %{sum / 8:0.0}, en kötü %{worst:0.0}, örnek başına {clock.ElapsedMilliseconds / 8} ms");
        Assert.True(sum / 8 <= maxAverageGapPercent, $"ortalama açık %{sum / 8:0.0}");
    }
}
