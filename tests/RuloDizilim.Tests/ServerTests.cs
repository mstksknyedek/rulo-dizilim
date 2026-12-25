using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using RuloDizilim.Program;

namespace RuloDizilim.Tests;

public sealed class ServerTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "rd-" + Guid.NewGuid().ToString("N"));
    private readonly Station station;
    private readonly LocalServer server;
    private readonly HttpClient http = new();
    private bool stopped;

    public ServerTests()
    {
        var settings = new Settings(dir);
        Assert.Empty(settings.Save(new("x", "4321", new() { new("FOLYO", "Folyo", new() { 105, 137 }, 0, 1.5, 0, 1) }), checkFolder: false));
        station = new Station(new DemoSource(), settings, dir);
        server = new LocalServer(0, r => Server.Answer(r, station, true, () => stopped = true));
        http.BaseAddress = new Uri($"http://localhost:{server.Port}/");
    }

    public void Dispose() { http.Dispose(); server.Dispose(); station.Dispose(); Directory.Delete(dir, true); }

    private JsonElement Ask(string path, object? body = null, string? pin = null)
    {
        using var m = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
        if (body != null) { m.Headers.Add("X-Rulo", "1"); m.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"); }
        if (pin != null) m.Headers.Add("X-Sifre", pin);
        using var r = http.SendAsync(m).Result;
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    }

    /// <summary>Tarayıcının göndereceği ham istek; yanıtın ilk satırındaki durum kodu.</summary>
    private int Raw(string head, string body = "", int pause = 0)
    {
        using var c = new TcpClient("127.0.0.1", server.Port);
        var s = c.GetStream();
        foreach (string part in new[] { head.Replace("\n", "\r\n") + "\r\n\r\n", body })
        {
            var b = Encoding.UTF8.GetBytes(part);
            s.Write(b, 0, b.Length); Thread.Sleep(pause);
        }
        string? line = new StreamReader(s).ReadLine();
        return line == null ? 0 : int.Parse(line.Split(' ')[1]);
    }

    [Fact]
    public void Sayfa_liste_dizilim_ve_resim_sunucudan_gelir()
    {
        Assert.Contains("Rulo Dizilim", http.GetStringAsync("").Result);
        Assert.Equal(Server.Who, http.GetStringAsync("api/kim").Result);
        var first = Ask("api/basla").GetProperty("dosyalar")[0];
        Assert.Equal("Köşe Büfe", first.GetProperty("ad").GetString());
        Assert.Equal(JsonValueKind.Null, Ask("api/ac/" + first.GetProperty("id").GetString(), new { }).GetProperty("hata").ValueKind);
        JsonElement d;
        while ((d = Ask("api/durum")).GetProperty("durum").GetString() == "aciliyor") Thread.Sleep(50);
        var ids = d.GetProperty("isler").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToList();
        var r = http.GetAsync("api/resim/" + ids[0]).Result;
        Assert.Equal("image/svg+xml", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal(station.Find(ids[0])!.Image, r.Content.ReadAsByteArrayAsync().Result);
        var a = Ask("api/diz", new { cevap = ids.ToDictionary(i => i, _ => "FOLYO"), adet = new Dictionary<string, int> { [ids[0]] = 500 }, bosluk = new Dictionary<string, double> { ["FOLYO"] = 0.5 } });
        Assert.Equal(0.5, a.GetProperty("malzemeler")[0].GetProperty("bosluk").GetDouble());
        // Dizilim ekranında başka rulo seçilir.
        JsonElement Roll(double w) => Ask("api/diz", new { cevap = ids.ToDictionary(i => i, _ => "FOLYO"), rulo = new Dictionary<string, double> { ["FOLYO"] = w } }).GetProperty("malzemeler")[0];
        var widths = Roll(0).GetProperty("secenekler").EnumerateArray().ToList();
        Assert.Single(widths, o => o.GetProperty("oneri").GetBoolean() && o.GetProperty("secili").GetBoolean());
        foreach (var o in widths.Where(o => o.GetProperty("enler").GetArrayLength() == 1))
        {
            double w = o.GetProperty("enler")[0].GetDouble(); var x = Roll(w);
            Assert.Equal(w, Assert.Single(x.GetProperty("rulolar").EnumerateArray()).GetProperty("en").GetDouble());
            Assert.Equal(w, x.GetProperty("secenekler").EnumerateArray().Single(k => k.GetProperty("secili").GetBoolean()).GetProperty("enler")[0].GetDouble());
        }
        Assert.Contains("ruloya dizilemedi", Ask("api/kaydet", new { cevap = ids.ToDictionary(i => i, _ => "FOLYO"), rulo = new Dictionary<string, double> { ["FOLYO"] = 99 } }).GetProperty("hata").GetString());
        Assert.Equal(HttpStatusCode.NotFound, http.GetAsync("api/resim/yok").Result.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, http.GetAsync("baska").Result.StatusCode);
    }

    [Fact]
    public void Ayarlar_dogru_sifreyle_acilir()
    {
        Assert.Equal("Şifre yanlış.", Ask("api/ayar/oku", new { }, "1234").GetProperty("hata").GetString());
        Assert.Equal("Folyo", Ask("api/ayar/oku", new { }, "4321").GetProperty("malzemeler")[0].GetProperty("ad").GetString());
        Assert.Equal("Şifre yanlış.", Ask("api/ayar/yaz", new { klasor = "y", malzemeler = Array.Empty<int>() }).GetProperty("hata").GetString());
        Assert.Contains("Klasör".ToLowerInvariant(), Ask("api/ayar/yaz", new { klasor = "/yok/böyle", malzemeler = new[] { new { kod = "FOLYO", ad = "Folyo", enler = new[] { 105 }, bosluk = 0, bindirme = 1.5, bitis = 0, pay = 1 } } }, "4321").GetProperty("hata").GetString());
    }

    [Fact]
    public void Baska_siteden_gelen_istek_reddedilir()
    {
        string post = "POST /api/kapat HTTP/1.1\nHost: localhost\nContent-Length: 0";
        Assert.Equal(403, Raw(post));
        Assert.Equal(403, Raw(post + "\nX-Rulo: 1\nSec-Fetch-Site: cross-site"));
        Assert.Equal(403, Raw("GET /api/basla HTTP/1.1\nHost: kotu.example"));
        Assert.False(stopped);
        Assert.Equal(200, Raw(post + "\nX-Rulo: 1\nSec-Fetch-Site: same-origin"));
        Assert.True(stopped);
    }

    [Fact]
    public void Parca_parca_gelen_bos_ve_bozuk_istekler()
    {
        const string head = "POST /api/ayar/oku HTTP/1.1\nHost: 127.0.0.1:5\nX-Rulo: 1\ncontent-length: ";
        Assert.Equal(200, Raw(head + "2", "{}", pause: 100));
        Assert.Equal(0, Raw(head + "99999999999"));
        Assert.Equal(0, Raw(head + "-1"));
        Assert.Equal(0, Raw("bozuk"));
        Assert.Equal(500, Raw("POST /api/diz HTTP/1.1\nHost: localhost\nX-Rulo: 1\nContent-Length: 3", "{{{"));
        var idle = Enumerable.Range(0, 30).Select(_ => new TcpClient("127.0.0.1", server.Port)).ToList(); // tarayıcının boş bağlantıları
        Assert.Equal(Server.Who, http.GetStringAsync("api/kim").Result);
        idle.ForEach(c => c.Dispose());
    }
}
