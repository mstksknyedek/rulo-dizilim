namespace RuloDizilim.Program;

/// <summary>
/// Bir çıktı sayfasını 1:1 ölçekte TIFF'e döker. Resimler yeniden örneklenmez: CorelDRAW'dan hangi noktalar geldiyse onlar basılır.
/// Dosyanın sol kenarı rulonun sol kenarıdır; dizilimin başı altta kalır, dönmeyen iş dik görünür.
/// </summary>
public static class PrintFile
{
    /// <param name="Left">Resmin sol kenarı, işin net sol kenarından cm (dış çizgi taşıyorsa eksi).</param>
    /// <param name="Top">Resmin üst kenarı, işin net üst kenarından aşağı doğru cm.</param>
    public sealed record Art(TiledImage Image, double Left, double Top);

    public static int Pixels(double units, int dpi) => (int)Math.Round(units / Units.PerCm / 2.54 * dpi, MidpointRounding.AwayFromZero);

    /// <summary>Net resim yerine her yanı çevreleyen çizgiyle gelir; ölçü tutmuyorsa yanlış ölçekte basmaktansa durulur.</summary>
    public static Art Match(TiledImage image, DrawnGroup g, int dpi)
    {
        // Sınır yüzde değildir: 4 metrelik işte binde 3, 1 cm eder. En çok 3 nokta ya da 1 mm.
        bool Near(double cm, int px) => Math.Abs(cm / 2.54 * dpi - px) <= Math.Max(3, dpi / 25.4);
        // CorelDRAW istenenden başka çözünürlükte verdiyse iş o oranda büyür ya da küçülür.
        foreach (double real in new[] { image.Size.DpiX, image.Size.DpiY })
            if (real > 0 && Math.Abs(real / dpi - 1) > 0.001)
                throw new InvalidOperationException(FormattableString.Invariant($"{g.Name}: CorelDRAW resmi {dpi} yerine {real:0.##} dpi verdi; işin ölçüsü değişirdi, basılmadı."));
        var o = g.Outer.W > 0 ? g.Outer : g.Box;
        if (Near(o.W, image.Width) && Near(o.H, image.Height)) return new Art(image, o.X - g.Box.X, g.Box.Top - o.Top);
        if (Near(g.WidthCm, image.Width) && Near(g.HeightCm, image.Height)) return new Art(image, 0, 0);
        // Dış çizginin kalınlığı öğrenilemediyse: resim her yandan eşit ve az taşar, ortalanır.
        double ex = image.Width * 2.54 / dpi - g.WidthCm, ey = image.Height * 2.54 / dpi - g.HeightCm;
        if (ex is > 0 and <= 3 && ey is > 0 and <= 3 && Math.Abs(ex - ey) <= 0.2 + 5.08 / dpi) return new Art(image, -ex / 2, -ey / 2);
        throw new InvalidOperationException(FormattableString.Invariant($"{g.Name}: CorelDRAW resmi yanlış ölçüde verdi ({image.Width}x{image.Height} nokta, beklenen {o.W / 2.54 * dpi:0}x{o.H / 2.54 * dpi:0})."));
    }

    /// <summary>
    /// Yazılan dosyayı diskten okuyup ölçer. Dpi ne olursa olsun dosya ve içindeki her parça kendi santimetresinde olmalı;
    /// yalnızca noktaya yuvarlama payı (1 nokta) kabul edilir. Tutmazsa dosya baskıya verilmez.
    /// </summary>
    /// <param name="size">İş kimliği → çizimdeki net en ve boy, cm.</param>
    public static TiffSize Check(string path, RollLayout l, Sheet s, MaterialRule m, int dpi, Func<string, (double W, double H)> size)
    {
        var t = TiffSize.Read(path);
        double dot = 2.54 / dpi * 1.01;
        void Same(string what, double real, double wanted)
        {
            if (!(Math.Abs(real - wanted) <= dot)) throw new InvalidOperationException(Sistem.Tr($"Ölçü tutmuyor, dosya baskıya verilmedi. {what}: {real:0.##} cm, olması gereken {wanted:0.##} cm."));
        }
        if (t.DpiX != dpi || t.DpiY != dpi) throw new InvalidOperationException(Sistem.Tr($"Ölçü tutmuyor, dosya baskıya verilmedi. Dosyada {t.DpiX:0.##} dpi yazıyor, olması gereken {dpi}."));
        Same("Dosyanın eni", t.WidthCm, l.Roll.WidthCm - l.Roll.EdgeLeftCm - l.Roll.EdgeRightCm);
        Same("Dosyanın boyu", t.HeightCm, Units.ToCm(s.Length));
        double Cm(double from, double to) => (Pixels(to, dpi) - Pixels(from, dpi)) * 2.54 / dpi;
        foreach (var p in l.Placements.Where(p => p.Y >= s.StartY && p.Y < s.StartY + s.Length))
        {
            var job = p.Piece.Job;
            var (w, h) = size(job.Id);
            Same(job.Name + " işinin eni", job.WidthCm, w); Same(job.Name + " işinin boyu", job.HeightCm, h);
            double extra = 2 * ((job.BleedCm ?? m.BleedCm) + (job.FinishCm ?? m.FinishCm)); // kıvırma payı
            bool whole = p.Piece.PanelCount == 1;
            double pw = whole ? w + extra : Units.ToCm(p.Piece.CropW), ph = whole ? h + extra : Units.ToCm(p.Piece.CropH);
            Same(job.Name + " parçasının eni", Cm(p.X, p.X + p.W), p.Rotated ? ph : pw);
            Same(job.Name + " parçasının boyu", Cm(p.Y - s.StartY, p.Y - s.StartY + p.H), p.Rotated ? pw : ph);
        }
        return t;
    }

    private readonly record struct Spot(Art Art, bool Rotated, int X0, int X1, int R0, int R1, int Sx, int Sy);

    public static void Write(string path, RollLayout l, Sheet s, MaterialRule m, int dpi, Func<string, Art> art, Action<double> progress)
    {
        int P(double u) => Pixels(u, dpi);
        int width = P(Units.FromCm(l.Roll.WidthCm - l.Roll.EdgeLeftCm - l.Roll.EdgeRightCm)), height = P(s.Length);
        var spots = new List<Spot>();
        foreach (var p in l.Placements.Where(p => p.Y >= s.StartY && p.Y < s.StartY + s.Length))
        {
            var a = art(p.Piece.Job.Id);
            double margin = Units.FromCm((p.Piece.Job.BleedCm ?? m.BleedCm) + (p.Piece.Job.FinishCm ?? m.FinishCm));
            double full = Units.FromCm(p.Piece.Job.HeightCm) + 2 * margin;
            spots.Add(new Spot(a, p.Rotated, P(p.X), P(p.X + p.W), height - P(p.Y - s.StartY + p.H), height - P(p.Y - s.StartY),
                P(p.Piece.CropX) - P(margin + a.Left * Units.PerCm), P(full - p.Piece.CropY - p.Piece.CropH) - P(margin + a.Top * Units.PerCm)));
        }
        var images = spots.Select(x => x.Art.Image).Distinct().ToList();
        // Renk profili ancak bütün işlerde aynıysa yazılır.
        byte[]? icc = images.Count > 0 && images.All(i => i.Icc != null && i.Icc.SequenceEqual(images[0].Icc!)) ? images[0].Icc : null;

        const int band = TiffWriter.StripRows * 8;
        using var tiff = new TiffWriter(path, width, height, dpi, icc);
        var data = new byte[(long)width * 4 * Math.Min(band, height)];
        for (int top = 0; top < height; top += band)
        {
            int rows = Math.Min(band, height - top), start = top;
            Parallel.For(0, rows, () => new uint[width], (r, _, line) =>
            {
                Array.Clear(line, 0, width); // CMYK'da 0 beyazdır
                foreach (var x in spots)
                    if (start + r >= x.R0 && start + r < x.R1) Fill(line, x, start + r);
                Buffer.BlockCopy(line, 0, data, r * width * 4, width * 4);
                return line;
            }, _ => { });
            tiff.Write(data, rows);
            if (images.Sum(i => i.Cached) > 800) images.ForEach(i => i.Trim()); // 200 MB
            progress((double)(top + rows) / height);
        }
        tiff.Finish();
    }

    private static void Fill(uint[] line, Spot p, int r)
    {
        const int T = TiledImage.Tile;
        var img = p.Art.Image;
        int x0 = Math.Max(0, p.X0), x1 = Math.Min(line.Length, p.X1);
        // Yuvarlama yüzünden parçanın kenarında 1 noktalık beyaz çizgi kalmasın: kenardaki nokta bir kez tekrarlanır.
        bool turned = p.Rotated;
        int along = turned ? img.Height : img.Width, other = turned ? img.Width : img.Height;
        int fixedAt = turned ? p.R1 - 1 - r + p.Sx : r - p.R0 + p.Sy; // saat yönünün tersine 90°: tasarımın üstü sola, sağı yukarı gelir
        int shift = (turned ? p.Sy : p.Sx) - p.X0; // kaynak = hedef x + shift
        if (fixedAt < -1 || fixedAt > other) return;
        fixedAt = Math.Max(0, Math.Min(fixedAt, other - 1));
        int from = Math.Max(x0, -shift), to = Math.Min(x1, along - shift);
        if (from >= to) return;
        for (int x = from; x < to;)
        {
            int s = x + shift, n = Math.Min(T - s % T, to - x);
            if (!turned) Array.Copy(img.TileAt(s / T, fixedAt / T), fixedAt % T * T + s % T, line, x, n);
            else
            {
                var tile = img.TileAt(fixedAt / T, s / T);
                for (int i = 0, at = s % T * T + fixedAt % T; i < n; i++, at += T) line[x + i] = tile[at];
            }
            x += n;
        }
        if (from > x0 && from == -shift) line[from - 1] = line[from];
        if (to < x1 && to == along - shift) line[to] = line[to - 1];
    }
}
