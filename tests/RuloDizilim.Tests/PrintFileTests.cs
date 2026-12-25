using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RuloDizilim.Program;

namespace RuloDizilim.Tests;

public sealed class PrintFileTests : IDisposable
{
    private readonly string dir = Make.TempDir();
    public void Dispose() => Directory.Delete(dir, true);
    private string At(string n) => Path.Combine(dir, n);

    private static void Save(string path, int w, int h, int dpi, Func<int, int, uint> pixel, byte[]? icc = null)
    {
        using var t = new TiffWriter(path, w, h, dpi, icc);
        for (int y = 0; y < h; y += 128)
        {
            int n = Math.Min(128, h - y);
            var b = new byte[w * n * 4];
            var u = MemoryMarshal.Cast<byte, uint>(b.AsSpan());
            for (int i = 0; i < u.Length; i++) u[i] = pixel(i % w, y + i / w);
            t.Write(b, n);
        }
        t.Finish();
    }

    private static uint Pixel(TiledImage t, int x, int y) => t.TileAt(x / 256, y / 256)[y % 256 * 256 + x % 256];

    [Theory]
    [InlineData(1, 1), InlineData(255, 65), InlineData(700, 513)]
    public void Yazilan_TIFF_noktasi_noktasina_geri_okunur(int w, int h)
    {
        // Üç bölge: düz renk, desen, sıkışmayan gürültü (LZW tablosu dolup sıfırlanır).
        uint P(int x, int y) => y % 3 == 0 ? 0xFF000000 : y % 3 == 1 ? (uint)(x << 8 | y) : (uint)(x * 73856093 ^ y * 19349663) * 2654435761u >> 3;
        var cache = new Dictionary<(int, int), uint>();
        uint Q(int x, int y) => cache.TryGetValue((x, y), out uint v) ? v : cache[(x, y)] = P(x, y);
        Save(At("a.tif"), w, h, 150, Q, new byte[] { 1, 2, 3, 4, 5 });
        using var t = new TiledImage(At("a.tif"), At("a.ham"));
        Assert.Equal((w, h), (t.Width, t.Height));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, t.Icc);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (Q(x, y) != Pixel(t, x, y)) Assert.Fail($"{x},{y}");
    }

    [Fact]
    public void Her_nokta_rulodaki_dogru_yerine_dogru_yonde_basilir()
    {
        const int dpi = 40;
        // Bölünen büyük iş, dönen iş, kıvırma payı ve dış çizgisi taşan iş.
        var rule = new MaterialRule { Id = "B", Name = "B", FinishCm = 3, Rolls = { new RollSpec { WidthCm = 100 } } };
        var sizes = new (string Id, double W, double H, int Q, double Line)[] { ("a", 260, 150, 1, 0), ("b", 96d, 20d, 2, 0d), ("c", 30d, 90d, 3, 1d), ("d", 12d, 7d, 9, 0d) };
        var result = Optimizer.Run(sizes.Select(s => new Job { Id = s.Id, MaterialId = "B", WidthCm = s.W, HeightCm = s.H, Quantity = s.Q }).ToList(), new[] { rule });
        Assert.True(result.Ok);
        var layout = result.Materials[0].Recommended.Rolls.Single();
        Assert.Contains(layout.Placements, p => p.Rotated); Assert.Contains(layout.Placements, p => !p.Rotated);
        Assert.Contains(layout.Placements, p => p.Piece.PanelCount > 1); Assert.True(layout.Sheets.Count > 1);

        // Her nokta kendi yerini taşır: iş no, x, y (sol üstten).
        var art = new Dictionary<string, PrintFile.Art>();
        for (int i = 0; i < sizes.Length; i++)
        {
            var s = sizes[i]; int no = i + 1;
            var g = new DrawnGroup(s.Id, s.W, s.H, Array.Empty<byte>(), "") { Box = new Box(5, 5, s.W, s.H), Outer = new Box(5 - s.Line, 5 - s.Line, s.W + 2 * s.Line, s.H + 2 * s.Line) };
            Save(At(s.Id), PrintFile.Pixels(Units.FromCm(g.Outer.W), dpi), PrintFile.Pixels(Units.FromCm(g.Outer.H), dpi), dpi, (x, y) => (uint)(no << 28 | x << 14 | y));
            art[s.Id] = PrintFile.Match(new TiledImage(At(s.Id), At(s.Id + ".ham")), g, dpi);
        }
        int seen = 0;
        foreach (var sheet in layout.Sheets)
        {
            PrintFile.Write(At("s.tif"), layout, sheet, rule, dpi, id => art[id], _ => { });
            using var t = new TiledImage(At("s.tif"), At("s.ham"));
            Assert.Equal(PrintFile.Pixels(Units.FromCm(98), dpi), t.Width);
            Assert.Equal(PrintFile.Pixels(sheet.Length, dpi), t.Height);
            foreach (var p in layout.Placements.Where(p => p.Y >= sheet.StartY && p.Y < sheet.StartY + sheet.Length))
            {
                seen++;
                int no = Array.FindIndex(sizes, s => s.Id == p.Piece.Job.Id) + 1; var s = sizes[no - 1];
                // Parçanın içinde 5×5 nokta; cm, parçanın sol altından.
                double pw = Units.ToCm(p.Piece.CropW), ph = Units.ToCm(p.Piece.CropH);
                foreach (double fu in new[] { 0.02, 0.2, 0.5, 0.8, 0.98 })
                    foreach (double fv in new[] { 0.02, 0.2, 0.5, 0.8, 0.98 })
                    {
                        double u = fu * pw, v = fv * ph;
                        // Rulodaki yer: dönmüşse saat yönünün tersine 90° (sağ yukarı, yukarı sola gider).
                        double rx = Units.ToCm(p.X) + (p.Rotated ? ph - v : u), ry = Units.ToCm(p.Y - sheet.StartY) + (p.Rotated ? u : v);
                        uint got = Pixel(t, (int)(rx / 2.54 * dpi), (int)(t.Height - ry / 2.54 * dpi));
                        double jx = Units.ToCm(p.Piece.CropX) + u - 3 + s.Line, jy = s.H + 3 + s.Line - Units.ToCm(p.Piece.CropY) - v; // resimdeki yer, sol üstten cm
                        bool inside = jx > 0.2 && jy > 0.2 && jx < s.W + 2 * s.Line - 0.2 && jy < s.H + 2 * s.Line - 0.2, outside = jx < -0.2 || jy < -0.2 || jx > s.W + 2 * s.Line + 0.2 || jy > s.H + 2 * s.Line + 0.2;
                        if (outside) Assert.Equal(0u, got);
                        if (!inside) continue;
                        Assert.Equal(no, (int)(got >> 28));
                        Assert.InRange((got >> 14 & 0x3FFF) - jx / 2.54 * dpi, -2.1, 2.1);
                        Assert.InRange((got & 0x3FFF) - jy / 2.54 * dpi, -2.1, 2.1);
                    }
            }
        }
        Assert.Equal(layout.Placements.Count, seen);
        foreach (var a in art.Values) a.Image.Dispose();
    }

    [Theory]
    [InlineData(67), InlineData(150)]
    public void Dip_dibe_dizilen_islerin_arasinda_beyaz_cizgi_kalmaz(int dpi)
    {
        var rule = new MaterialRule { Id = "F", Name = "F", GapCm = 0, Rolls = { new RollSpec { WidthCm = 52.1, EdgeLeftCm = 1, EdgeRightCm = 1 } } };
        // Enine 5 tane 10,02 cm sığar; kesirli ölçü her sütunda başka türlü yuvarlanır.
        var result = Optimizer.Run(new[] { new Job { Id = "a", MaterialId = "F", WidthCm = 10.02, HeightCm = 23.33, Quantity = 15 } }, new[] { rule });
        Assert.True(result.Ok, string.Join(" ", result.Errors));
        var l = result.Materials[0].Recommended.Rolls.Single();
        Assert.Equal(3 * 23.33, l.LengthCm, 2);
        var g = new DrawnGroup("a", 10.02, 23.33, Array.Empty<byte>(), "") { Box = new Box(0, 0, 10.02, 23.33) };
        Save(At("a"), PrintFile.Pixels(10020, dpi), PrintFile.Pixels(23330, dpi), dpi, (_, _) => 0x11223344);
        using var img = new TiledImage(At("a"), At("a.ham"));
        PrintFile.Write(At("s.tif"), l, l.Sheets.Single(), rule, dpi, _ => PrintFile.Match(img, g, dpi), _ => { });
        using var t = new TiledImage(At("s.tif"), At("s.ham"));
        for (int y = 0; y < t.Height; y++) for (int x = 0; x < t.Width; x++) if (Pixel(t, x, y) != 0x11223344) Assert.Fail($"{x},{y} / {t.Width}x{t.Height}");
    }

    /// <summary>Dpi yalnızca keskinliği değiştirir: aynı dizilimde her parça ve içindeki desen her dpi'da aynı santimetrede çıkar.</summary>
    [Theory]
    [InlineData(30), InlineData(72), InlineData(100), InlineData(150), InlineData(300)]
    public void Dpi_degisince_islerin_olcusu_degismez(int dpi)
    {
        var rule = new MaterialRule { Id = "F", Name = "F", GapCm = 1, Rolls = { new RollSpec { WidthCm = 24 } } };
        var sizes = new (string Id, double W, double H)[] { ("a", 21.5, 9.3), ("b", 12.34, 7.77), ("c", 5, 17.25), ("d", 40, 25.6) };
        var result = Optimizer.Run(sizes.Select(s => new Job { Id = s.Id, MaterialId = "F", WidthCm = s.W, HeightCm = s.H }).ToList(), new[] { rule });
        Assert.True(result.Ok);
        var l = result.Materials[0].Recommended.Rolls.Single(); var sheet = l.Sheets.Single();
        Assert.Contains(l.Placements, p => p.Rotated); Assert.Contains(l.Placements, p => p.Piece.PanelCount > 1);
        var art = sizes.ToDictionary(s => s.Id, s =>
        {
            int w = PrintFile.Pixels(Units.FromCm(s.W), dpi), h = PrintFile.Pixels(Units.FromCm(s.H), dpi);
            // İçte, kenarlardan dörtte bir içeride ikinci renk: yalnızca dış kenar değil, desen de ölçülür.
            Save(At(s.Id), w, h, dpi, (x, y) => x >= w / 4 && x < w - w / 4 && y >= h / 4 && y < h - h / 4 ? 2u : 1u);
            return PrintFile.Match(new TiledImage(At(s.Id), At(s.Id + ".ham")), new DrawnGroup(s.Id, s.W, s.H, Array.Empty<byte>(), "") { Box = new Box(0, 0, s.W, s.H) }, dpi);
        });
        PrintFile.Write(At("s.tif"), l, sheet, rule, dpi, id => art[id], _ => { });
        (double, double) Size(string id) { var s = sizes.Single(s => s.Id == id); return (s.W, s.H); }
        var file = PrintFile.Check(At("s.tif"), l, sheet, rule, dpi, Size);
        double dot = 2.54 / dpi; double cm(int px) => px * dot;
        Assert.InRange(file.WidthCm - (l.Roll.WidthCm - l.Roll.EdgeLeftCm - l.Roll.EdgeRightCm), -dot, dot); Assert.InRange(file.HeightCm - Units.ToCm(sheet.Length), -dot, dot);

        using (var t = new TiledImage(At("s.tif"), At("s.ham")))
            foreach (var p in l.Placements)
            {
                // Parçanın ortasından enine ve boyuna yürünür, renkli noktalar sayılır.
                int x0 = PrintFile.Pixels(p.X + p.W / 2.0, dpi), y0 = t.Height - PrintFile.Pixels(p.Y + p.H / 2.0, dpi);
                (int All, int Inner) Walk(int dx, int dy)
                {
                    int all = 0, inner = 0;
                    foreach (int way in new[] { 1, -1 })
                        for (int i = way == 1 ? 0 : 1; ; i++)
                        {
                            int x = x0 + dx * i * way, y = y0 + dy * i * way;
                            uint c = x < 0 || y < 0 || x >= t.Width || y >= t.Height ? 0 : Pixel(t, x, y);
                            if (c == 0) break;
                            all++; if (c == 2) inner++;
                        }
                    return (all, inner);
                }
                var across = Walk(1, 0); var along = Walk(0, 1);
                if (p.Rotated) (across, along) = (along, across);
                Assert.InRange(cm(across.All) - Units.ToCm(p.Piece.CropW), -1.01 * dot, 1.01 * dot);
                Assert.InRange(cm(along.All) - Units.ToCm(p.Piece.CropH), -1.01 * dot, 1.01 * dot);
                if (p.Piece.PanelCount > 1) continue;
                Assert.InRange(cm(across.Inner) - Size(p.Piece.Job.Id).Item1 / 2, -2.01 * dot, 2.01 * dot);
                Assert.InRange(cm(along.Inner) - Size(p.Piece.Job.Id).Item2 / 2, -2.01 * dot, 2.01 * dot);
            }
        foreach (var a in art.Values) a.Image.Dispose();

        // Denetim boş değil: yanlış dpi yazılmış, boyu kısalmış ya da çizimdekinden başka ölçüde dizilmiş dosya geçmez.
        void Bad(Action a) => Assert.Contains("Ölçü tutmuyor", Assert.Throws<InvalidOperationException>(a).Message);
        Bad(() => PrintFile.Check(At("s.tif"), l, sheet, rule, dpi, id => id == "b" ? (12.34 * 1.02 + dot, 7.77) : Size(id)));
        Save(At("kisa.tif"), file.Width, file.Height - 3, dpi, (_, _) => 0); Bad(() => PrintFile.Check(At("kisa.tif"), l, sheet, rule, dpi, Size));
        Save(At("dpi.tif"), file.Width, file.Height, dpi + 1, (_, _) => 0); Bad(() => PrintFile.Check(At("dpi.tif"), l, sheet, rule, dpi, Size));
    }

    [Fact]
    public void CorelDRAW_baska_cozunurlukte_ya_da_az_farkli_olcude_verirse_basilmaz()
    {
        // 4 metrelik işte 1 cm fark: eskiden yüzde payına sığardı.
        var g = new DrawnGroup("Cephe", 400, 10, Array.Empty<byte>(), "") { Box = new Box(0, 0, 400, 10), Outer = new Box(0, 0, 400, 10) };
        int W(double cm) => PrintFile.Pixels(Units.FromCm(cm), 72);
        void Try(string n, double w, int dpi, bool ok)
        {
            Save(At(n), W(w), W(10), dpi, (_, _) => 0);
            using var t = new TiledImage(At(n), At(n + ".ham"));
            if (ok) PrintFile.Match(t, g, 72); else Assert.Throws<InvalidOperationException>(() => PrintFile.Match(t, g, 72));
        }
        Try("tam", 400, 72, true); Try("uzun", 401, 72, false); Try("kisa", 399, 72, false); Try("dpi", 400, 96, false);
    }

    [Fact]
    public void Yanlis_olcude_gelen_resim_basilmaz()
    {
        Save(At("x"), 100, 50, 10, (_, _) => 0);
        using var t = new TiledImage(At("x"), At("x.ham"));
        var g = new DrawnGroup("Tabela", 25.4, 12.7, Array.Empty<byte>(), "") { Box = new Box(0, 0, 25.4, 12.7) };
        Assert.Equal((0, 0), (PrintFile.Match(t, g, 10).Left, PrintFile.Match(t, g, 10).Top));
        // Kalınlığı bilinmeyen dış çizgi: 1'er cm her yandan taşıyor.
        var line = PrintFile.Match(t, g with { WidthCm = 23.4, HeightCm = 10.7, Box = new Box(0, 0, 23.4, 10.7) }, 10);
        Assert.Equal((-1, -1), (Math.Round(line.Left, 6), Math.Round(line.Top, 6)));
        // Yalnızca bir yönde büyükse çizgi değil, yanlış ölçüdür.
        Assert.Throws<InvalidOperationException>(() => PrintFile.Match(t, g with { WidthCm = 23.4, Box = new Box(0, 0, 23.4, 12.7) }, 10));
        Assert.Contains("20 yerine 10 dpi", Assert.Throws<InvalidOperationException>(() => PrintFile.Match(t, g, 20)).Message);
        Assert.Contains("yanlış ölçüde", Assert.Throws<InvalidOperationException>(() => PrintFile.Match(t, g with { WidthCm = 30, HeightCm = 15, Box = new Box(0, 0, 30, 15) }, 10)).Message);
    }

    /// <summary>Pillow (libtiff) ile yazılmış 5×3 CMYK dosyalar: sıkıştırmasız ve LZW.</summary>
    [Theory]
    [InlineData("SUkqAAgAAAAKAAABBAABAAAABQAAAAEBBAABAAAAAwAAAAIBAwAEAAAAhgAAAAMBAwABAAAAAQAAAAYBAwABAAAABQAAABEBBAABAAAAjgAAABUBAwABAAAABAAAABYBBAABAAAAAwAAABcBBAABAAAAPAAAABwBAwABAAAAAQAAAAAAAAAIAAgACAAIAAAABwAKAAcBFAAHAh4ABwMoAAcEABQHAQoUBwIUFAcDHhQHBCgUBwUAKAcCCigHAxQoBwQeKAcFKCgHBg==")]
    [InlineData("SUkqAEIAAACAAAAAcAAqBgEKQMBB6BgMUQMCAAKAcAgqJgIKRMBh6JgQURMCgAUAcBAqRgMKSMCB6RgUUSMDQEAACgAAAQMAAQAAAAUAAAABAQMAAQAAAAMAAAACAQMABAAAAMAAAAADAQMAAQAAAAUAAAAGAQMAAQAAAAUAAAARAQQAAQAAAAgAAAAVAQMAAQAAAAQAAAAWAQMAAQAAAAMAAAAXAQQAAQAAADkAAAAcAQMAAQAAAAEAAAAAAAAACAAIAAgACAA=")]
    public void Baska_programin_TIFFi_okunur(string base64)
    {
        File.WriteAllBytes(At("p.tif"), Convert.FromBase64String(base64));
        using var t = new TiledImage(At("p.tif"), At("p.ham"));
        Assert.Equal((5, 3), (t.Width, t.Height));
        for (int y = 0; y < 3; y++) for (int x = 0; x < 5; x++) Assert.Equal((uint)(x * 10 | y * 20 << 8 | 7 << 16 | (x + y) << 24), Pixel(t, x, y));
    }

    [Fact]
    public void Hazirlanirken_geri_gelinince_durur_yarim_dosya_kalmaz_yeniden_kaydedilir()
    {
        var settings = new Settings(At("ayar"));
        Assert.Empty(settings.Save(new("x", "1234", new() { new("BRANDA", "Branda", new() { 160, 320 }, 0, 1.5, 0, 1, null, 50) }), checkFolder: false));
        using var s = new Station(new DemoSource(), settings, At("cikti"));
        JsonElement J(object o) => JsonSerializer.SerializeToElement(o);
        JsonElement Wait(Func<JsonElement, bool> until) { for (int i = 0; i < 1500; i++) { var d = J(s.Status()); if (until(d)) return d; Thread.Sleep(10); } throw new TimeoutException(J(s.Status()).ToString()); }
        string Print() => J(s.Status()).GetProperty("baski").GetProperty("durum").GetString()!;
        s.Open(J(s.Files())[0].GetProperty("id").GetString()!);
        var answers = Wait(d => d.GetProperty("durum").GetString() == "hazir").GetProperty("isler").EnumerateArray().ToDictionary(j => j.GetProperty("id").GetString()!, _ => "BRANDA");
        string Save(int dpi) => J(s.Arrange(answers, true, null, new() { ["BRANDA"] = dpi })).GetProperty("klasor").GetString()!;

        string folder = Save(60);
        Assert.True(Directory.Exists(folder));
        s.Cancel();
        Wait(_ => Print() != "yapiliyor");
        Assert.Equal("", Print()); Assert.False(s.Busy);
        Assert.False(Directory.Exists(folder));
        Assert.Empty(J(s.Past()).GetProperty("isler").EnumerateArray());

        folder = Save(30);
        Wait(_ => Print() != "yapiliyor");
        Assert.Equal("tamam", Print());
        s.Cancel(); // biten dosyaya dokunmaz
        Assert.NotEmpty(Directory.GetFiles(folder, "*.tif"));
    }

    [Fact]
    public void Birlikte_secilen_dosyalar_tek_klasore_tek_dizilimle_yazilir()
    {
        var settings = new Settings(At("ayar"));
        Assert.Empty(settings.Save(new("x", "1234", new() { new("FOLYO", "Folyo", new() { 152 }, 0, 1.5, 0, 1, null, 40) }), checkFolder: false));
        using var s = new Station(new DemoSource(), settings, At("cikti"));
        JsonElement J(object o) => JsonSerializer.SerializeToElement(o);
        JsonElement Wait(Func<JsonElement, bool> until) { for (int i = 0; i < 1500; i++) { var d = J(s.Status()); if (until(d)) return d; Thread.Sleep(20); } throw new TimeoutException(J(s.Status()).ToString()); }
        var ids = J(s.Files()).EnumerateArray().Skip(1).Select(f => f.GetProperty("id").GetString()!).ToList();
        Assert.Null(s.Open(ids));
        var jobs = Wait(d => d.GetProperty("durum").GetString() == "hazir").GetProperty("isler").EnumerateArray().ToList();
        // Tek "FOLYO BASKI" başlığı bütün parçalara, adetler kendi parçalarına gitti.
        Assert.Equal(new[] { 1, 5, 1, 12, 1, 2, 1, 10, 8, 7, 5 }, jobs.Select(j => j.GetProperty("adet").GetInt32()));
        Assert.Equal(10, jobs.Count(j => j.GetProperty("oneri").GetString() == "FOLYO")); Assert.Equal("-", jobs[6].GetProperty("oneri").GetString());
        var r = J(s.Arrange(jobs.ToDictionary(j => j.GetProperty("id").GetString()!, j => j.GetProperty("oneri").GetString()!), true));
        var b = Wait(d => d.GetProperty("baski").GetProperty("durum").GetString() is "tamam" or "hata").GetProperty("baski");
        Assert.Equal("", b.GetProperty("hata").GetString());
        // Dosyalardaki dolu alan, iki tasarımın bütün parçalarının alanına eşit: hiçbiri eksik ya da küçülmüş değil.
        double area = 0;
        int n = 0;
        foreach (string f in Directory.GetFiles(r.GetProperty("klasor").GetString()!, "*.tif"))
        {
            using var t = new TiledImage(f, At(n++ + ".ham"));
            for (int y = 0; y < t.Height; y++) for (int x = 0; x < t.Width; x++) if (Pixel(t, x, y) != 0) area += 2.54 / 40 * 2.54 / 40;
        }
        double net = jobs.Where(j => j.GetProperty("oneri").GetString() == "FOLYO").Sum(j => { double w = j.GetProperty("en").GetDouble(), h = j.GetProperty("boy").GetDouble(); return (w * h - Math.Pow(Math.Min(w, h) / 4, 2)) * j.GetProperty("adet").GetInt32(); });
        Assert.InRange(area / net, 0.99, 1.01);

        void Check(Station x)
        {
            var left = J(x.Files());
            Assert.Equal(new[] { false, true, true }, left.EnumerateArray().Select(f => f.GetProperty("basim").ValueKind == JsonValueKind.String));
            var past = J(x.Past());
            Assert.Equal(2, past.GetProperty("bugunIs").GetInt32());
            Assert.Equal(2, Assert.Single(past.GetProperty("isler").EnumerateArray()).GetProperty("isler").GetArrayLength());
        }
        Check(s);
        using var again = new Station(new DemoSource(), settings, At("cikti")); Check(again);
    }

    [Fact]
    public void Kaydedince_her_sayfa_icin_en_cok_5_metrelik_TIFF_yazilir()
    {
        var settings = new Settings(At("ayar"));
        Assert.Empty(settings.Save(new("x", "1234", new() { new("FOLYO", "Folyo Şeffaf", new() { 105 }, 1, 1.5, 0, 1, null, 50), new("BRANDA", "Branda", new() { 160 }, 1, 1.5, 0, 1, null, 50) }), checkFolder: false));
        using var s = new Station(new DemoSource(), settings, At("cikti"));
        JsonElement J(object o) => JsonSerializer.SerializeToElement(o);
        s.Open(J(s.Files())[0].GetProperty("id").GetString()!);
        JsonElement Wait(Func<JsonElement, bool> until) { for (int i = 0; i < 1500; i++) { var d = J(s.Status()); if (until(d)) return d; Thread.Sleep(20); } throw new TimeoutException(J(s.Status()).ToString()); }
        var jobs = Wait(d => d.GetProperty("durum").GetString() == "hazir").GetProperty("isler").EnumerateArray().ToList();
        string Id(double en) => jobs.Single(j => j.GetProperty("en").GetDouble() == en).GetProperty("id").GetString()!;
        var answers = jobs.ToDictionary(j => j.GetProperty("id").GetString()!, _ => "-");
        answers[Id(47)] = "FOLYO"; answers[Id(20)] = "FOLYO"; answers[Id(400)] = "BRANDA";
        Assert.Contains("30 ile 400", J(s.Arrange(answers, true, null, new() { ["FOLYO"] = 5 })).GetProperty("hata").GetString());
        var r = J(s.Arrange(answers, true, new() { [Id(20)] = 500, [Id(47)] = 20 }, new() { ["BRANDA"] = 35 }));
        Assert.False(r.TryGetProperty("hata", out _), r.ToString());
        Assert.True(J(s.Arrange(answers, true)).TryGetProperty("hata", out _)); // hazırlanırken ikinci kez başlamaz
        var b = Wait(d => d.GetProperty("baski").GetProperty("durum").GetString() is "tamam" or "hata").GetProperty("baski");
        Assert.Equal("", b.GetProperty("hata").GetString());
        Assert.Equal(100, b.GetProperty("yuzde").GetDouble(), 3);

        string folder = r.GetProperty("klasor").GetString()!;
        var files = b.GetProperty("dosyalar").EnumerateArray().ToList();
        Assert.Equal(Directory.GetFiles(folder, "*.tif").Select(Path.GetFileName).OrderBy(x => x), files.Select(f => f.GetProperty("ad").GetString()).OrderBy(x => x));
        Assert.Empty(Directory.GetFiles(folder, "*.yarim"));
        Assert.True(files.Count(f => f.GetProperty("kod").GetString() == "FOLYO") >= 2);
        Assert.All(files, f => Assert.InRange(f.GetProperty("metre").GetDouble(), 0.1, 5));
        Assert.All(files, f => Assert.Matches(@"^(Folyo Seffaf 105cm) \d - \d\.\d\dm 50dpi\.tif$|^Branda 160cm \d - \d\.\d\dm 35dpi\.tif$", f.GetProperty("ad").GetString()));

        // İlk ekran: solda işin yanında alındığı yazar, sağda geçmişe girer; yeniden açınca da durur.
        void Check(Station x)
        {
            var left = J(x.Files());
            Assert.StartsWith("Bugün", left[0].GetProperty("basim").GetString());
            Assert.False(left[0].GetProperty("degisti").GetBoolean());
            Assert.Equal(JsonValueKind.Null, left[1].GetProperty("basim").ValueKind);
            var past = J(x.Past());
            var one = Assert.Single(past.GetProperty("isler").EnumerateArray());
            Assert.Equal(("Köşe Büfe", files.Count, true), (one.GetProperty("ad").GetString(), one.GetProperty("dosya").GetInt32(), one.GetProperty("var").GetBoolean()));
            Assert.Equal(folder, x.PastFolder(one.GetProperty("id").GetString()!));
            Assert.Equal(files.Where(f => f.GetProperty("kod").GetString() == "BRANDA").Sum(f => f.GetProperty("metre").GetDouble()),
                past.GetProperty("bugun").EnumerateArray().Single(b => b.GetProperty("kod").GetString() == "BRANDA").GetProperty("metre").GetDouble(), 1);
        }
        Check(s);
        using (var again = new Station(new DemoSource(), settings, At("cikti"))) Check(again);
        // Kayıt silinse bile (ya da eski sürümde hazırlanmışsa) çıktı klasöründen tanınır.
        File.Delete(Path.Combine(settings.Dir, "gecmis.json"));
        using (var again = new Station(new DemoSource(), settings, At("cikti"))) Check(again);
        Directory.Delete(folder, true);
        Assert.False(J(s.Past()).GetProperty("isler")[0].GetProperty("var").GetBoolean());
    }
}
