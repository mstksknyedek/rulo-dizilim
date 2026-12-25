using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using RuloDizilim.Program;

namespace RuloDizilim.Tests;

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute() { if (!Sistem.Windows) Skip = "Yalnızca Windows"; }
}

public sealed class MockFactAttribute : FactAttribute
{
    public MockFactAttribute() { if (Environment.GetEnvironmentVariable("RD_MOCK") == null) Skip = "tests/mock derlenmemiş (RD_MOCK)"; }
}

/// <summary>CorelDRAW yerine VBScript ile yazılmış taklit nesne: çağrılar gerçek COM (IDispatch) üzerinden gider.</summary>
[SupportedOSPlatform("windows")]
public class CorelSourceTests
{
    private static T Sta<T>(Func<T> f)
    {
        T result = default!; Exception? error = null;
        var t = new Thread(() => { try { result = f(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        return error == null ? result : throw new Exception(error.ToString());
    }

    [WindowsFact]
    public void Sabitler_tur_kitapligindan_okunur()
    {
        var map = Sta(() => Com.Constants(Activator.CreateInstance(Type.GetTypeFromProgID("Scripting.FileSystemObject")!)!));
        Assert.Equal(8, map["ForAppending"]);
        Assert.Equal(-2, map["TristateUseDefault"]);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr dll, string name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateMock([MarshalAs(UnmanagedType.LPWStr)] string tlb, [MarshalAs(UnmanagedType.IDispatch)] out object mock);

    /// <summary>tests/mock: parametreleri CorelDRAW gibi DispInvoke ile sıkı denetleyen C++ nesnesi.</summary>
    private static object Mock()
    {
        string dll = Environment.GetEnvironmentVariable("RD_MOCK")!;
        var create = Marshal.GetDelegateForFunctionPointer<CreateMock>(GetProcAddress(LoadLibraryW(dll), "CreateMock"));
        Marshal.ThrowExceptionForHR(create(Path.ChangeExtension(dll, ".tlb"), out object mock));
        return mock;
    }

    [MockFact]
    public void Olculer_ByRef_double_olarak_geri_doner()
    {
        foreach (var (outline, width) in new[] { (false, 70.5), (true, 72.5) })
        {
            var a = new object?[] { 0d, 0d, 0d, 0d, outline };
            Sta(() => { Com.CallOut(Mock(), "GetBoundingBox", 4, a); return 0; });
            Assert.Equal(new object[] { 1.5, -2.25, width, 40d, outline }, a);
        }
    }

    [MockFact]
    public void Verilmeyen_parametreler_tur_kitapligindan_doldurulur()
    {
        string? r = Sta(() => Com.CallFull(Mock(), "ExportBitmap", new object?[] { "a.png", 802, 2 }) as string);
        Assert.Equal("a.png|802|2|4|0|0|72|-1|7|bos|bos", r);
        Assert.Equal("ExportBitmap(FileName:bstr, Filter:i4, Range:MockRange=1, ImageType:i4=4, Width:i4=0, Height:i4=0, ResolutionX:i4=72, UseColorProfile:bool=True, Compression:MockCompression=7, PaletteOptions:IMockRect=boş, ExportArea:IMockRect=boş)",
            Sta(() => Com.Describe(Mock(), "ExportBitmap")).Replace("=0)", "=boş)").Replace("IMockRect=0", "IMockRect=boş"));
    }

    [MockFact]
    public void Bos_nesne_parametresi_Nothing_olarak_gider()
    {
        // Atölyedeki hata: null VT_EMPTY olarak gider ve "tür uyuşmazlığı" verir.
        var e = Assert.ThrowsAny<Exception>(() => Sta(() => Com.Call(Mock(), "Strict", "a", null)));
        Assert.Contains("TYPEMISMATCH", e.Message);
        Assert.Equal("bos", Sta(() => Com.CallFull(Mock(), "Strict", new object?[] { "a" }) as string));
    }

    private static readonly Dictionary<string, int> Fake = new()
    {
        ["cdrCentimeter"] = 104, ["cdrGroupShape"] = 107, ["cdrPNG"] = 802, ["cdrTIFF"] = 772, ["cdrCMYKColorImage"] = 5, ["cdrSelection"] = 102, ["cdrRGBColorImage"] = 4, ["cdrNormalAntiAliasing"] = 101, ["cdrTextShape"] = 106, ["cdrBitmapShape"] = 105
    };

    [WindowsFact]
    public void Gruplar_makroyla_ayni_kurallarla_ve_dogru_sirayla_okunur()
    {
        string dir = Make.TempDir();
        string wsc = Path.Combine(dir, "corel.wsc"), cdr = Path.Combine(dir, "iş.cdr");
        File.WriteAllText(wsc, Script, Encoding.ASCII);
        File.WriteAllText(cdr, "ozgun");
        var steps = new List<(int, int)>();
        var steps2 = new List<(double, double)>();
        string trace = "";
        var prints = new List<string>();
        var d = Sta(() =>
        {
            object app = Marshal.BindToMoniker("script:" + wsc);
            using var s = new CorelSource(() => app, _ => Fake);
            var r = s.Read(cdr, (a, b) => steps.Add((a, b)), new Notes.Name[] { new("FOLYO", "folyo"), new("BRANDA", "branda") });
            // Baskı için yeniden açılır: 4. iş 150, 1. iş 200 dpi CMYK TIFF.
            s.Export(cdr, new[] { (r.Groups[3], 150), (r.Groups[0], 200) }, dir, new Notes.Name[] { new("FOLYO", "folyo"), new("BRANDA", "branda") }, (i, f) => prints.Add(i + Path.GetExtension(f) + " " + File.ReadAllText(f)));
            Assert.Contains("yeniden açın", Assert.Throws<InvalidOperationException>(() => s.Export(cdr, new[] { (r.Groups[0] with { Box = new Box(0, 0, 1, 1) }, 200) }, dir, Array.Empty<Notes.Name>(), (_, _) => { })).Message);
            var o = s.Shoot(cdr, new Notes.Name[] { new("FOLYO", "folyo"), new("BRANDA", "branda") }, () => false, (a, b) => steps2.Add((a, b)));
            Assert.All(steps2, x => Assert.True(x.Item1 < x.Item2 && x.Item2 <= 1)); Assert.Equal(steps2.OrderBy(x => x.Item1), steps2);
            Assert.Equal("g3+g2+g1+x+t+zemin+burger+t+fiyat+foto+n", Encoding.ASCII.GetString(Assert.Single(o.Pages)).Trim()); // gizli katmandaki yok
            Assert.Equal(new[] { "3 ADET", "2 ADET FOLYO", "200X70CM BRANDA" }, o.Notes);
            Assert.Throws<OperationCanceledException>(() => s.Shoot(cdr, Array.Empty<Notes.Name>(), () => true, (_, _) => { }));
            trace = Com.Get<string>(app, "Trace");
            return r;
        });
        Assert.Equal(new[] { "S1 Grup 01", "Tabela, 2", "S1 Grup 03", "S1 Grup 04", "S1 Grup 05" }, d.Groups.Select(g => g.Name));
        Assert.Equal(new[] { 50d, 60d, 70.5, 200d, 62d }, d.Groups.Select(g => g.WidthCm));
        Assert.Equal(new[] { "g1", "g2", "g3", "zemin+burger+fiyat", "foto" }, d.Groups.Select(g => Encoding.ASCII.GetString(g.Image).Trim()));
        Assert.Equal(new[] { "0.tif zemin+burger+fiyat 772 5 150x150", "1.tif g1 772 5 200x200" }, prints);
        Assert.Equal(1, d.Loose); // yalnızca içi boş çizgi; yazı sayılmaz
        Assert.Equal(new[] { false, false, false, false, true }, d.Groups.Select(g => g.Leftover));
        Assert.Equal(new[] { "2 ADET FOLYO", "200X70CM BRANDA", "3 ADET" }, d.Notes.Select(n => n.Text));
        Assert.Equal(new Box(10, 41, 30, 5), d.Notes[0].Box);
        Assert.Equal(new[] { false, true, false, false, true }, d.Groups.Select(g => g.PhotoOnly)); Assert.Equal(1, d.Hidden); Assert.True(d.ScaleIsOne);
        Assert.Equal((5, 5), steps[^1]);
        // Taklit nesne tür bilgisi vermez ve ExportEx tanımaz: program sıradaki yollara geçip yine de resmi almalı.
        Assert.Contains("unit=104", trace); Assert.Contains("dirty=False", trace); Assert.Contains("close", trace);
        Assert.Equal("ozgun", File.ReadAllText(cdr));
        Directory.Delete(dir, true);
    }

    [WindowsFact]
    public void Yazilari_egriye_cevrilmis_dosyada_adetler_okunur()
    {
        string dir = Make.TempDir();
        string wsc = Path.Combine(dir, "corel.wsc"), cdr = Path.Combine(dir, "iş.cdr");
        string shapes = "";
        // Başlık, dört levha, her birinin üstünde kendi adedi; 7 ADET gruplu, 15 ADET okunamayan yazı. Sondaki çizim not değil.
        foreach (var (name, i) in new[] { "a1", "a8", "a15", "a7" }.Select((n, i) => (n, i)))
        {
            int x = i * 80;
            string note = $"Mk(\"\", {(name == "a15" ? 106 : 3)}, {x + 20}, 58, 34, 8, 0, True, \"@{SightTests.Picture(name)}\")";
            shapes += $"Mk(\"\", 107, {x}, 0, 70, 50, 0, True, \"p{i}\"), {(name == "a7" ? $"Holding(Mk(\"\", 107, {x + 20}, 58, 34, 8, 0, True, \"@{SightTests.Picture(name)}\"), {note})" : note)}, ";
        }
        shapes += $"Mk(\"\", 3, 0, 80, 310, 12, 0, True, \"@{SightTests.Picture("baslik")}\"), Mk(\"\", 3, 0, 300, 60, 8, 0, True, \"@{SightTests.Picture("tasarim")}\")";
        int a = Script.IndexOf("p.Shapes.Items = Array(Mk(", StringComparison.Ordinal), b = Script.IndexOf("  Set l = New List", StringComparison.Ordinal);
        File.WriteAllText(wsc, Script.Substring(0, a) + "p.Shapes.Items = Array(" + shapes + ")\r\n" + Script.Substring(b), Encoding.ASCII);
        File.WriteAllText(cdr, "ozgun");
        var names = new Notes.Name[] { new("FOLYO", "folyo"), new("BRANDA", "branda") };
        var prints = new List<string>();
        var d = Sta(() =>
        {
            object app = Marshal.BindToMoniker("script:" + wsc);
            using var s = new CorelSource(() => app, _ => new Dictionary<string, int>(Fake) { ["cdrCurveShape"] = 3 });
            var r = s.Read(cdr, (_, _) => { }, names, true);
            s.Export(cdr, new[] { (r.Groups[2], 200) }, dir, names, (i, f) => prints.Add(File.ReadAllText(f)));
            return r;
        });
        var jobs = d.Groups.Where(g => !g.Leftover).ToList();
        Assert.True(jobs.Count == 4, string.Join("; ", d.Groups.Select(g => $"{g.Box} {g.Leftover}").Concat(d.Notes.Select(n => $"{n.Box} {n.Text} {n.Eye}"))));
        var read = Notes.Read(jobs.Select(g => (g.Page, g.Box)).ToList(), d.Notes, names).Readings;
        Assert.Equal(new[] { 1, 8, 15, 7 }, read.Select(r => r.Quantity));
        Assert.All(read, r => { Assert.Equal("FOLYO", r.Material); Assert.Null(r.Problem); Assert.True(r.ByEye); });
        Assert.Equal("p2 772 5 200x200", Assert.Single(prints)); // notun kendisi baskıya girmez
        Assert.Equal((0d, 310d), (Assert.Single(d.View!.Areas).X, d.View.Areas[0].W));
        Assert.Contains("31 ADET - 70X50 - 3MM DEKOTA ÜZERİ FOLYO BASKI", d.View.Notes);
        Directory.Delete(dir, true);
    }

    private const string Script = """
<?xml version="1.0"?>
<component>
<public>
  <property name="Documents"><get/></property>
  <property name="ActiveDocument"><get/></property>
  <property name="Trace"><get/></property>
  <method name="OpenDocument"><parameter name="f"/></method>
  <method name="Quit"/>
</public>
<script language="VBScript"><![CDATA[
Dim log, selected, doc
Class List
  Public Items
  Public Property Get Count
    Count = UBound(Items) + 1
  End Property
  Public Function Item(i)
    Set Item = Items(i - 1)
  End Function
End Class
Class Lay
  Public Visible, Printable
End Class
Class Shp
  Public Name, [Type], ParentGroup, Layer, X, Y, W, H, O, Key, Shapes, Text, Fill, PowerClip
  Public Sub GetBoundingBox(ByRef a, ByRef b, ByRef c, ByRef d, u)
    a = X: b = Y: c = W: d = H
    If u Then c = W + O: d = H + O
  End Sub
  Public Property Get LeftX
    LeftX = X
  End Property
  Public Property Get BottomY
    BottomY = Y
  End Property
  Public Property Get SizeWidth
    SizeWidth = W
  End Property
  Public Property Get SizeHeight
    SizeHeight = H
  End Property
  Public Sub CreateSelection
    selected = Key
  End Sub
  Public Sub AddToSelection
    selected = selected & "+" & Key
  End Sub
End Class
Class Fil
  Public [Type]
End Class
Class Sty
  Public Text
End Class
Class Txt
  Public Story
End Class
Function MkText(t, x, y, w, h)
  Set MkText = Mk("", 106, x, y, w, h, 0, True, "t")
  Set MkText.Text = New Txt
  Set MkText.Text.Story = New Sty
  MkText.Text.Story.Text = t
  If t = "95 TL" Then MkText.Key = "fiyat"
End Function
Function Holding(g, child)
  g.Shapes.Items = Array(child)
  Set Holding = g
End Function
Class Pg
  Public Shapes
  Public Sub Activate
  End Sub
End Class
Class Flt
  Public Path
  Public Sub Finish
    Dim f
    If Left(selected, 1) = "@" And InStr(selected, "+") = 0 Then
      CreateObject("Scripting.FileSystemObject").CopyFile Mid(selected, 2), Path
      Exit Sub
    End If
    Set f = CreateObject("Scripting.FileSystemObject").CreateTextFile(Path)
    f.Write selected
    f.Close
  End Sub
End Class
Class Dc
  Public Pages, WorldScale
  Public Property Let Unit(v)
    log = log & " unit=" & v
  End Property
  Public Property Let Dirty(v)
    log = log & " dirty=" & CBool(v)
  End Property
  Public Sub ClearSelection
    selected = ""
  End Sub
  Public Sub Close
    log = log & " close"
  End Sub
  Public Function ExportBitmap(f, kind, range, img, w, h, rx, ry, aa)
    If Not ((kind = 802 And img = 4) Or (kind = 772 And img = 5)) Or range <> 102 Or rx < 1 Then Err.Raise 5
    If kind = 772 Then selected = selected & " " & kind & " " & img & " " & rx & "x" & ry
    Set ExportBitmap = New Flt
    ExportBitmap.Path = f
  End Function
End Class
Function Mk(name, kind, x, y, w, h, o, vis, key)
  Dim s
  Set s = New Shp
  s.Name = name: s.Type = kind: s.X = x: s.Y = y: s.W = w: s.H = h: s.O = o: s.Key = key
  Set s.ParentGroup = Nothing
  Set s.PowerClip = Nothing
  Set s.Fill = New Fil
  s.Fill.Type = 1
  If name = "cizgi" Then s.Fill.Type = 0
  Set s.Shapes = New List
  s.Shapes.Items = Array()
  Set s.Layer = New Lay
  s.Layer.Visible = vis: s.Layer.Printable = True
  Set Mk = s
End Function
Function get_Documents
  Set get_Documents = New List
  get_Documents.Items = Array()
End Function
Function get_ActiveDocument
  Set get_ActiveDocument = Nothing
End Function
Function get_Trace
  get_Trace = log
End Function
Function OpenDocument(f)
  Dim p, l
  Set doc = New Dc
  doc.WorldScale = 1
  Set p = New Pg
  Set p.Shapes = New List
  p.Shapes.Items = Array(Mk("", 107, 10, 0, 70.5, 40, 2, True, "g3"), Holding(Mk("Tabela; 2", 107, 90, 200, 60, 40, 0, True, "g2"), Mk("", 105, 0, 0, 1, 1, 0, True, "f")), _
    Mk("", 107, 5, 201, 50, 40, 0, True, "g1"), Mk("cizgi", 6, 0, 0, 5, 5, 0, True, "x"), MkText("2 ADET" & vbCr & "FOLYO", 10, 41, 30, 5), _
    Mk("", 6, 500, -300, 200, 70, 0, True, "zemin"), Mk("", 105, 510, -290, 30, 30, 0, True, "burger"), MkText("200X70CM BRANDA", 500, -229, 90, 5), _
    MkText("95 TL", 560, -280, 20, 5), Mk("", 105, 900, -300, 62, 35, 0, True, "foto"), _
    Holding(Mk("", 107, 0, 300, 9, 2, 0, True, "n"), MkText("3 ADET", 0, 300, 9, 2)), Mk("gizli", 107, 0, 0, 5, 5, 0, False, "y"))
  Set l = New List
  l.Items = Array(p)
  Set doc.Pages = l
  Set OpenDocument = doc
End Function
Sub Quit
End Sub
]]></script>
</component>
""";
}
