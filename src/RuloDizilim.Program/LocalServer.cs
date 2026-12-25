using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RuloDizilim.Program;

public sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string Header(string name) => Headers.TryGetValue(name, out string? v) ? v : "";
}

public sealed record Reply(byte[] Body, string Type, int Status = 200)
{
    public string Policy { get; init; } = "default-src 'self'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src 'self' data:; font-src 'self'; frame-ancestors 'none'";
    /// <summary>Yalnızca adresinde sürümü yazan küçük resimler saklanabilir.</summary>
    public string Cache { get; init; } = "no-store";
    public static Reply Text(string text, string type = "text/plain", int status = 200) => new(Encoding.UTF8.GetBytes(text), type + "; charset=utf-8", status);
    public static readonly Reply NotFound = Text("", status: 404);
}

/// <summary>
/// Yalnızca bu bilgisayardan ulaşılan küçük web sunucusu. Windows'un kendi sunucusu (http.sys) izin ayarı isteyebildiği,
/// ASP.NET Core da Windows 7'yi desteklemediği için doğrudan yerel bağlantı üzerinden konuşur.
/// </summary>
public sealed class LocalServer : IDisposable
{
    private const int MaxHead = 64 * 1024, MaxBody = 8 * 1024 * 1024;
    private readonly List<TcpListener> listeners = new();
    private readonly Func<Request, Reply> handler;
    public int Port { get; }

    /// <param name="port">0 verilirse boş bir kapı seçilir (testler için).</param>
    public LocalServer(int port, Func<Request, Reply> handler)
    {
        this.handler = handler;
        var four = new TcpListener(IPAddress.Loopback, port);
        four.Start(); listeners.Add(four);
        Port = ((IPEndPoint)four.LocalEndpoint).Port;
        // "localhost" önce IPv6'dan denenir; o da dinlenmezse her istek gecikir.
        try { var six = new TcpListener(IPAddress.IPv6Loopback, Port); six.Start(); listeners.Add(six); } catch (SocketException) { }
        foreach (var l in listeners) new Thread(() => Accept(l)) { IsBackground = true, Name = "Sunucu" }.Start();
    }

    private void Accept(TcpListener l)
    {
        while (true)
        {
            TcpClient c;
            try { c = l.AcceptTcpClient(); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                if (closed) return;
                Thread.Sleep(50); continue;
            }
            // Tarayıcı boş bağlantı açıp bekletebilir; her bağlantı kendi iş parçacığında.
            new Thread(() => Serve(c)) { IsBackground = true }.Start();
        }
    }

    private void Serve(TcpClient c)
    {
        using (c)
        {
            try
            {
                c.ReceiveTimeout = c.SendTimeout = 20000; c.NoDelay = true;
                using var s = c.GetStream();
                if (Read(s) is not { } r) return;
                Reply a;
                try { a = Allowed(r) ? handler(r) : Reply.Text("", status: 403); }
                catch (Exception e) { Log.Write("HATA " + r.Path + " " + e); a = Reply.Text("", status: 500); }
                byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 {a.Status} {(HttpStatusCode)a.Status}\r\nContent-Type: {a.Type}\r\nContent-Length: {a.Body.Length}\r\n" +
                    $"Content-Security-Policy: {a.Policy}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: {a.Cache}\r\nConnection: close\r\n\r\n");
                s.Write(head, 0, head.Length);
                if (r.Method != "HEAD") s.Write(a.Body, 0, a.Body.Length);
                c.Client.Shutdown(SocketShutdown.Send);
                c.ReceiveTimeout = 1000;
                while (s.Read(head, 0, head.Length) > 0) { } // karşı taraf kapatsın; yoksa yanıtın sonu kesilebilir
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    /// <summary>Yalnızca bu bilgisayardaki kendi sayfamız: başka bir site isteği başlatamaz.</summary>
    private static bool Allowed(Request r)
    {
        string host = r.Header("Host").Split(':')[0];
        return (host is "localhost" or "127.0.0.1") && (r.Header("Sec-Fetch-Site") is "" or "same-origin" or "none") && (r.Method is "GET" or "HEAD" || (r.Method == "POST" && r.Header("X-Rulo") == "1"));
    }

    private static Request? Read(Stream s)
    {
        var buffer = new byte[MaxHead];
        int got = 0, end;
        while ((end = HeadEnd(buffer, got)) < 0)
        {
            int n = got < buffer.Length ? s.Read(buffer, got, buffer.Length - got) : 0;
            if (n == 0) return null;
            got += n;
        }
        var lines = Encoding.UTF8.GetString(buffer, 0, end).Split('\n');
        var first = lines[0].Trim().Split(' ');
        if (first.Length != 3) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
            if (line.IndexOf(':') is > 0 and var at) headers[line.Substring(0, at).Trim()] = line.Substring(at + 1).Trim();
        int length = 0;
        if (headers.ContainsKey("Transfer-Encoding") || (headers.TryGetValue("Content-Length", out string? l) && !(int.TryParse(l, out length) && length is >= 0 and <= MaxBody))) return null;
        var body = new byte[length];
        int have = Math.Min(length, got - end);
        Array.Copy(buffer, end, body, 0, have);
        while (have < length) have += s.Read(body, have, length - have) is > 0 and var k ? k : throw new EndOfStreamException();
        return new Request(first[0], first[1].Split('?')[0], headers, body);
    }

    private static int HeadEnd(byte[] b, int n)
    {
        for (int i = 3; i < n; i++) if (b[i] == '\n' && b[i - 1] == '\r' && b[i - 2] == '\n' && b[i - 3] == '\r') return i + 1;
        return -1;
    }

    private volatile bool closed;
    public void Dispose() { closed = true; foreach (var l in listeners) l.Stop(); }
}
