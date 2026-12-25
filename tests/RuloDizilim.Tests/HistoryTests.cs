using System.IO.Compression;
using RuloDizilim.Program;

namespace RuloDizilim.Tests;

public sealed class HistoryTests : IDisposable
{
    private readonly string dir = Make.TempDir();
    public void Dispose() => Directory.Delete(dir, true);
    private string At(string name) => Path.Combine(dir, name);

    private History Open() => new(At("gecmis.json"), At("cikti"), n => n == "Folyo Seffaf" ? ("F", "Folyo Şeffaf") : null);

    [Fact]
    public void Tasarim_basildiktan_sonra_degisirse_soylenir()
    {
        var time = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        var h = Open();
        h.Add(new("1", "Büfe", @"F:\İş\Büfe.cdr", time, time.AddHours(1), "k1", new()));
        (string? Id, bool? Changed) Find(string path, DateTime modified) { var r = History.Find(h.All, new(path, "Büfe", modified.ToLocalTime())); return (r?.Entry.Id, r?.Changed); }
        Assert.Equal(("1", false), Find(@"f:\iş\büfe.cdr".Replace("iş", "İş"), time.AddSeconds(2)));
        Assert.Equal(("1", true), Find(@"F:\İş\Büfe.cdr", time.AddMinutes(5)));
        Assert.Equal((null, null), Find(@"F:\Başka\Büfe.cdr", time)); // aynı adlı başka müşteri
        h.Add(new("2", "Büfe", @"F:\İş\Büfe.cdr", time.AddMinutes(5), time.AddHours(2), "k2", new()));
        Assert.Equal(("2", false), Find(@"F:\İş\Büfe.cdr", time.AddMinutes(5)));
        Assert.Equal(new[] { "2", "1" }, Open().All.Select(e => e.Id));
    }

    [Fact]
    public void Eski_surumlerin_baski_dosyalari_klasorden_taninir_yarim_kalan_alinmaz()
    {
        void Put(string folder, params string[] files) { Directory.CreateDirectory(At("cikti/" + folder)); foreach (string f in files) File.WriteAllText(At($"cikti/{folder}/{f}"), ""); }
        Put("KOSE BUFE - İLAVE 2026-12-24 15-30-00", "Folyo Seffaf 105cm 1 - 5.00m 200dpi.tif", "Mesh 160cm 1 - 1.25m 100dpi.tif", "rapor.html");
        Put("Yarım 2026-12-24 16-00-00", "Mesh 160cm 1 - 1.25m 100dpi.tif", "Mesh 160cm 2 - 1.25m 100dpi.tif.yarim");
        Put("Eski 2026-12-23 09-00-00", "rapor.html"); Put("Başka klasör", "a.tif");
        var e = Assert.Single(Open().All);
        Assert.Equal(("KOSE BUFE - İLAVE", new DateTime(2026, 12, 24, 15, 30, 0)), (e.Ad, e.Zaman));
        Assert.Equal(new[] { ("F", "Folyo Şeffaf", 105d, 5d, 200), ("", "Mesh", 160d, 1.25, 100) }, e.Dosyalar.Select(d => (d.Kod, d.Malzeme, d.En, d.Metre, d.Dpi)).OrderBy(d => d.Item3));
        Assert.True(History.Find(Open().All, new("x.cdr", "KOSE BUFE - İLAVE", e.Zaman.AddDays(1)))!.Value.Changed);
        Assert.False(History.Find(Open().All, new("x.cdr", "KOSE BUFE - İLAVE", e.Zaman.AddDays(-1)))!.Value.Changed);
    }

    [Fact]
    public void Bozuk_kayit_programi_durdurmaz()
    {
        File.WriteAllText(At("gecmis.json"), "{bozuk");
        Assert.Empty(Open().All);
    }

    [Fact]
    public void Cdr_icindeki_onizleme_okunur_yoksa_bos_doner()
    {
        byte[] png = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        using (var z = new ZipArchive(File.Create(At("a.cdr")), ZipArchiveMode.Create))
            foreach (var (name, data) in new[] { ("content/root.dat", new byte[5]), ("previews/thumbnail.png", png), ("previews/page1.png", new byte[100]) })
                using (var s = z.CreateEntry(name).Open()) s.Write(data, 0, data.Length);
        Assert.Equal(png, CdrFiles.Preview(At("a.cdr"))!.Value.Image);
        Assert.Equal("image/png", CdrFiles.Preview(At("a.cdr"))!.Value.Type);
        File.WriteAllText(At("b.cdr"), "RIFF eski biçim");
        Assert.Null(CdrFiles.Preview(At("b.cdr")));
        Assert.Null(CdrFiles.Preview(At("yok.cdr")));
    }
}
