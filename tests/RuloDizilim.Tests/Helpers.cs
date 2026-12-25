namespace RuloDizilim.Tests;

internal static class Make
{
#if NETFRAMEWORK
    public static readonly System.Text.Encoding Turkish = System.Text.Encoding.GetEncoding(1254);
#else
    public static readonly System.Text.Encoding Turkish = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1254)!;
#endif
    public static string TempDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rd-" + Guid.NewGuid().ToString("N"))).FullName;

    public static MaterialRule Material(double gap = 1, params double[] widths) => new()
    {
        Id = "M", Name = "Malzeme", GapCm = gap,
        Rolls = widths.Select(w => new RollSpec { WidthCm = w }).ToList()
    };

    public static Job Job(double w, double h, int qty = 1, string id = "J", Action<Job>? set = null)
    {
        var j = new Job { Id = id, Name = id, MaterialId = "M", WidthCm = w, HeightCm = h, Quantity = qty };
        set?.Invoke(j);
        return j;
    }

    public static MaterialResult Run(MaterialRule m, params Job[] jobs)
    {
        var r = Optimizer.Run(jobs, new[] { m });
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        return Assert.Single(r.Materials);
    }

    public static RollLayout At(this MaterialResult r, double width) =>
        r.Candidates.First(c => !c.Mixed && c.Rolls[0].Roll.WidthCm == width).Rolls[0];

    public static List<Placement> PanelsOf(this RollLayout l, string id = "J", int copy = 1) =>
        l.Placements.Where(p => p.Piece.Job.Id == id && p.Piece.Copy == copy).OrderBy(p => p.Piece.PanelNo).ToList();

    public static double Cm(int u) => Units.ToCm(u);
}
