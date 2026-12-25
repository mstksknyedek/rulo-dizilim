using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RuloDizilim.Program;

public static class Start
{
    public static void Main(string[] args)
    {
        try { Run(args); }
        catch (Exception e) { Log.Write("HATA program açılamadı: " + e); throw; }
    }

    private static void Run(string[] args)
    {
        bool demo = args.Contains("--deneme"), noWindow = args.Contains("--penceresiz");
        int port = demo ? 47818 : 47817; // ayrı kapılar: açık kalmış bir deneme, asıl programın yerine geçmesin
        string url = $"http://localhost:{port}/";

        // Zaten açıksa ikinci kez başlatmak yerine pencereyi göster.
        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) })
        {
            try
            {
                string who = http.GetStringAsync(url + "api/kim").GetAwaiter().GetResult();
                if (who == Server.Who) { Browser.Show(url); return; }
                // Eski sürüm arkada açık kalmış: kapansın, yerine bu geçsin.
                http.DefaultRequestHeaders.Add("X-Rulo", "1");
                http.PostAsync(url + "api/kapat", new StringContent("")).GetAwaiter().GetResult();
                Thread.Sleep(3000);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
        }

        string data = demo ? Path.Combine(Path.GetTempPath(), "RuloDizilim-deneme")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RuloDizilim");
        string output = demo ? Path.Combine(data, "cikti") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rulo Dizilim");
        Directory.CreateDirectory(data);
        Log.File = Path.Combine(data, "gunluk.txt");

        var settings = new Settings(data);
        if (demo && !settings.Ready)
            settings.Save(new("deneme", "1234", new()
            {
                new("FOLYO", "Folyo", new() { 105, 137, 152 }, 0, 1.5, 0, 1), new("OWV", "One way", new() { 137, 152 }, 0, 1.5, 0, 1),
                new("BRANDA", "Branda", new() { 160, 320 }, 0, 1.5, 4, 1), new("KUMLAMA", "Kumlama", new() { 122 }, 0, 1.5, 0, 1)
            }), checkFolder: false);

        IDrawingSource source;
        if (demo) source = new DemoSource();
        else if (Sistem.Windows)
        {
            // Program zorla kapatıldıysa geride büyük geçici dosyalar kalmış olabilir.
            string left = Path.Combine(Path.GetTempPath(), "RuloDizilim");
            try { if (Directory.Exists(left)) Directory.Delete(left, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            source = new CorelSource();
        }
        else { Console.Error.WriteLine("Yalnızca Windows'ta çalışır. Denemek için: --deneme"); return; }

        using var station = new Station(source, settings, output);
        using var stop = new ManualResetEventSlim();
        int quiet = 0;
        using (new LocalServer(port, r => { quiet = 0; return Server.Answer(r, station, demo, stop.Set); }))
        {
            Log.Write($"{Server.Who} başladı{(demo ? " (deneme)" : "")}, {Environment.OSVersion.VersionString}, .NET {Environment.Version}, {(Environment.Is64BitProcess ? 64 : 32)} bit, {Environment.ProcessorCount} çekirdek");
            if (!noWindow) Browser.Show(url);
            // Pencere kapanınca program da kapanır. Saat yerine tur sayılır; bilgisayar uykudan kalkınca kapanmasın.
            while (!stop.Wait(TimeSpan.FromSeconds(10)))
            {
                if (noWindow || station.Busy) quiet = 0; // baskı dosyası yarım kalmasın
                if (++quiet > 18) break;
            }
            Thread.Sleep(200); // "kapat" isteğinin yanıtı gitsin
        }
        Log.Write("Kapandı");
    }
}

public sealed record Answers(Dictionary<string, string> Cevap, Dictionary<string, int>? Adet, Dictionary<string, int>? Dpi = null, Dictionary<string, double>? Bosluk = null, Dictionary<string, double>? Rulo = null);

public static class Browser
{
    public static void Show(string url)
    {
        if (!Sistem.Windows) return;
        // Windows 7'de Edge çoğunlukla yoktur; varsayılan tarayıcı da sayfayı açamayan Internet Explorer olabilir.
        string window = $"--app={url} --start-maximized --no-first-run";
        foreach (var info in new[] { new ProcessStartInfo("msedge", window), new ProcessStartInfo("chrome", window), new ProcessStartInfo("firefox", url), new ProcessStartInfo(url) })
        {
            info.UseShellExecute = true;
            try { Process.Start(info); return; }
            catch (System.ComponentModel.Win32Exception e) { Log.Write("Tarayıcı: " + e.Message); }
        }
    }
}

public static class Server
{
    public const string Version = "1.5", Who = "RuloDizilim " + Version;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string? Show(string? folder)
    {
        if (folder == null || !Directory.Exists(folder)) return "Bu işin klasörü silinmiş.";
        if (Sistem.Windows) Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        return null;
    }

    private static Reply J(object? o) => Reply.Text(JsonSerializer.Serialize(o, Json), "application/json");
    private static T Body<T>(Request r) => JsonSerializer.Deserialize<T>(r.Body, Json) ?? throw new JsonException("Boş istek.");

    public static Reply Answer(Request r, Station s, bool demo, Action stop)
    {
        bool Pin() => s.Settings.PinMatches(r.Header("X-Sifre"));
        string[] p = r.Path.Trim('/').Split('/');
        string id = p.Length == 3 ? Uri.UnescapeDataString(p[2]) : "", what = p.Length == 3 ? $"{p[0]}/{p[1]}/" : string.Join("/", p);
        switch (r.Method, what)
        {
            case ("GET", ""):
                using (var page = new StreamReader(typeof(Server).Assembly.GetManifestResourceStream("ekran.html")!)) return Reply.Text(page.ReadToEnd(), "text/html");
            case ("GET", "api/kim"): return Reply.Text(Who);
            case ("POST", "api/kapat"): stop(); return J(new { });
            case ("GET", "api/durum"): return J(s.Status());
            case ("GET", "api/basla"):
                var files = s.Settings.Ready ? s.Files() : null;
                if (files != null) s.WantAll();
                return J(new
                {
                    deneme = demo, surum = Version, hazir = s.Settings.Ready, sifreli = s.Settings.HasPin, malzemeler = s.Settings.Materials.Select(m => new { kod = m.Id, ad = m.Name }),
                    dosyalar = files, gecmis = s.Past(), baskida = s.Printing
                });
            case ("POST", "api/ac/"): return J(new { hata = s.Open(id) });
            case ("POST", "api/ac"): return J(new { hata = s.Open(Body<List<string>>(r)) });
            case ("POST", "api/vazgec"): s.Cancel(); return J(new { });
            case ("GET", "api/resim/"): return s.Find(id) is { } j ? new Reply(j.Image, j.ImageType) : Reply.NotFound;
            case ("GET", "api/kucuk/"): return s.Preview(id) is { } k ? new Reply(k.Image, k.Type) : Reply.NotFound;
            case ("GET", "api/gorseller"): return J(s.Shooting());
            case ("POST", "api/gorsel/"): s.Want(id, true); return J(new { });
            // Adres dosyanın sürümünü de taşır; resim değişince adres de değişir. 0: küçük resim.
            case ("GET", "api/sayfa/") when id.Split('.') is { Length: 2 } a && int.TryParse(a[1], out int n):
                return s.Shot(a[0], n) is { } big ? new Reply(big.Image, big.Type) { Cache = "private, max-age=604800" } : Reply.NotFound;
            case ("GET", _) when p.Length == 2 && p[0] == "yazi":
                using (var from = typeof(Server).Assembly.GetManifestResourceStream("yazi/" + p[1]))
                {
                    if (from == null) return Reply.NotFound;
                    var font = new MemoryStream(); from.CopyTo(font);
                    return new Reply(font.ToArray(), "font/woff2") { Cache = "private, max-age=604800" };
                }
            case ("POST", "api/gecmis/"): return J(new { hata = Show(s.PastFolder(id)) });
            case ("POST", "api/diz"): { var a = Body<Answers>(r); return J(s.Arrange(a.Cevap, save: false, a.Adet, null, a.Bosluk, a.Rulo)); }
            case ("POST", "api/kaydet"):
                try { var a = Body<Answers>(r); return J(s.Arrange(a.Cevap, save: true, a.Adet, a.Dpi, a.Bosluk, a.Rulo)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("HATA " + e); return J(new { hata = "Kaydedilemedi: " + e.Message }); }
            case ("POST", "api/klasor"):
                Show(s.LastFolder); return J(new { });
            case ("GET", "rapor"):
                return s.LastReport is { } f && File.Exists(f) ? Reply.Text(File.ReadAllText(f), "text/html") with { Policy = "default-src 'none'; style-src 'unsafe-inline'" } : Reply.NotFound;
            case ("POST", "api/ayar/"):
                if (!Pin()) return J(new { hata = "Şifre yanlış." });
                if (id == "oku") return J(s.Settings.Read());
                if (id != "yaz") return Reply.NotFound;
                try { var e = s.Settings.Save(Body<Settings.Form>(r)); return J(new { hata = e.Count > 0 ? string.Join(" ", e) : null }); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return J(new { hata = "Ayarlar yazılamadı: " + e.Message }); }
            default: return Reply.NotFound;
        }
    }
}
