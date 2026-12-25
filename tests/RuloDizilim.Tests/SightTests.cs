using RuloDizilim.Program;

namespace RuloDizilim.Tests;

/// <summary>Eğriye çevrilmiş notlar: yazi/ altındaki resimler uydurma metinlerle çizilmiştir.</summary>
public class SightTests
{
    private static readonly Notes.Name[] Names = { new("FOLYO", "folyo"), new("BRANDA", "branda") };
    public static string Picture(string name) => Path.Combine(AppContext.BaseDirectory, "yazi", name + ".png");
    private static Sight.Seen? Read(string name) => Sight.Read(File.ReadAllBytes(Picture(name)), Names.Select(n => n.Text));

    [Theory]
    [InlineData("a1", "1 ADET")]
    [InlineData("a8", "8 ADET")]
    [InlineData("a15", "15 ADET")]
    [InlineData("a7", "7 ADET")]
    [InlineData("baslik", "31 ADET - 70X50 - 3MM DEKOTA ÜZERİ FOLYO BASKI")]
    public void Egriye_cevrilmis_not_resminden_okunur(string name, string text)
    {
        var s = Read(name);
        Assert.NotNull(s);
        Assert.Equal(text, s!.Text);
        Assert.True(s.Sure >= 0.8 && s.Known >= 0.8, $"{s}");
        Assert.True(Notes.IsNote(s.Text, Names));
    }

    [Fact]
    public void Tasarimdaki_yazi_not_sanilmaz() => Assert.False(Read("tasarim") is { Known: >= 0.5 } s && Notes.IsNote(s.Text, Names));

    [Fact]
    public void Bozuk_resim_programi_durdurmaz()
    {
        byte[] png = File.ReadAllBytes(Picture("a8"));
        Assert.Null(Sight.Read(Array.Empty<byte>(), Array.Empty<string>()));
        Assert.Null(Sight.Read(new byte[200], Array.Empty<string>()));
        Assert.Null(Sight.Read(png.Take(png.Length / 3).ToArray(), Array.Empty<string>()));
    }

    [Fact]
    public void Iyi_secilemeyen_not_sorulur()
    {
        Reading One(double? eye) => Notes.Read(new[] { (1, new Box(0, 0, 70, 50)) }, new[] { new DrawnNote(1, new Box(20, 55, 30, 6), "7 ADET FOLYO") { Eye = eye } }, Names).Readings[0];
        Assert.False(One(null).ByEye); Assert.Null(One(null).Problem);
        Assert.True(One(1).ByEye); Assert.Null(One(1).Problem); Assert.Equal(61, One(1).Top);
        Assert.Contains("resimden okundu", One(0.6).Problem);
    }
}
