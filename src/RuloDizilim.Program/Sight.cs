using System.IO.Compression;

namespace RuloDizilim.Program;

/// <summary>
/// Eğriye çevrilmiş yazıyı resminden okur. Tasarımcılar dosyayı çoğu kez yazıları eğriye çevirip gönderir; o zaman "8 ADET"
/// CorelDRAW için yazı değil çizimdir. İnternet, kurulum ya da ek kitaplık gerekmez: harfleri tanıyan küçük ağ exe'nin içindedir
/// (tools/harf/egit.py ile eğitilir).
/// </summary>
public static class Sight
{
    /// <param name="Text">Büyük harfle okunan; satırlar boşlukla ayrılır.</param>
    /// <param name="Sure">0-1: en zayıf rakamın ve sözcüklerin güveni.</param>
    /// <param name="Known">Harflerin ne kadarı sayı, ölçü ya da bilinen sözcük çıktı.</param>
    public sealed record Seen(string Text, double Sure, double Known);

    private const string Classes = "0123456789ABCÇDEFGĞHIİJKLMNOÖPQRSŞTUÜVWXYZ-/+.,:()*'&%";
    private const int N = 20, Digits = 10;
    private static readonly int Letters = Classes.IndexOf('-');

    private static readonly string[] Common = ("ADET AD TANE FOLYO BASKI BASKILAR BASKISI BASILACAK BASILMAYACAK YAPILACAK YAPILIP DEĞİŞTİRİLECEK DEKOTA DEKOTALI ÜZERİ ÜZERİNE ONE WAY VISION BRANDA VİNİL MESH DELİKLİ KUMLAMA BUZLU KUŞGÖZÜ LAMİNASYON LAMİNASYONLU SELEFON " +
        "MAT PARLAK AVRUPA TENTE PEÇESİ KESİM KESİMLİ DEKUPE STICKER ETİKET ŞEFFAF BEYAZ SİYAH FOREKS FOREX PLEKSİ PLEKSİGLAS KOMPOZİT ALÜMİNYUM KAĞIT CITYLIGHT KANVAS AFİŞ MIKNATIS MAGNET FOTOBLOK KÖPÜK HER BİR BİRİNDEN TOPLAM VE İLE İÇİN İPTAL ÇİFT TEK YÖN YÖNLÜ TARAF TARAFLI ÖN ARKA " +
        "CM MM MT METRE ÖLÇÜ OLÇÜ LEVHA LEVHALARI TABELA CAM CAMA MONTAJ GÖRSEL GÖRSELİ BASKILI YAPIŞTIRMA GERMANİA ARAÇ YAN YAZILAR SAĞ SOL ÜST ALT KAPI VİTRİN KALINLIK KALIN İNCE AHŞAP MDF SAC KARTON").Split(' ');

    public static Seen? Read(byte[] png, IEnumerable<string> words) => Png.Darkness(png) is { } p ? Read(p.Ink, p.W, p.H, words) : null;

    // ---- Resimden harflere ----

    private sealed class Blob { public int X0, Y0, X1, Y1; public List<(int Y, int A, int B)> Runs = new(); public int W => X1 - X0; public int H => Y1 - Y0; }

    private sealed class Row { public int Top, Bottom; public List<Blob> Blobs = new(); public int H => Bottom - Top; }

    /// <summary>Bitişik koyu bölgeler (yatay parçalarla).</summary>
    private static List<Blob> Blobs(byte[] ink, int w, int h, byte limit)
    {
        var runs = new List<(int Y, int A, int B)>();
        var up = new List<int>();
        int Root(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        int above = 0;
        for (int y = 0; y < h; y++)
        {
            int first = runs.Count, k = above;
            for (int x = 0; x < w; x++)
            {
                if (ink[y * w + x] < limit) continue;
                int a = x; while (x < w && ink[y * w + x] >= limit) x++;
                int me = runs.Count; runs.Add((y, a, x)); up.Add(me);
                while (k < first && runs[k].B < a) k++;
                for (int j = k; j < first && runs[j].A <= x; j++) up[Root(me)] = Root(j);
            }
            above = first;
        }
        var map = new Dictionary<int, Blob>();
        for (int i = 0; i < runs.Count; i++)
        {
            int r = Root(i);
            var (y, a, b) = runs[i];
            if (!map.TryGetValue(r, out var o)) map[r] = o = new Blob { X0 = a, X1 = b, Y0 = y, Y1 = y + 1 };
            o.Runs.Add(runs[i]); o.X0 = Math.Min(o.X0, a); o.X1 = Math.Max(o.X1, b); o.Y1 = y + 1;
        }
        return map.Values.ToList();
    }

    private static Seen? Read(byte[] ink, int w, int h, IEnumerable<string> words)
    {
        int darkest = ink.Max(b => (int)b);
        if (darkest < 40) return null;
        var blobs = Blobs(ink, w, h, (byte)Math.Max(20, darkest / 2));
        if (blobs.Count is < 2 or > 1500) return null;
        int tall = blobs.Max(b => b.H);
        blobs.RemoveAll(b => b.W * b.H < tall * tall * 0.002 || (b.W < 2 && b.H < 2));

        var rows = new List<Row>();
        foreach (var b in blobs.OrderByDescending(b => b.H))
        {
            var row = rows.Where(r => Math.Min(r.Bottom, b.Y1) - Math.Max(r.Top, b.Y0) >= 0.5 * b.H).OrderByDescending(r => r.H).FirstOrDefault();
            if (row == null) rows.Add(row = new Row { Top = b.Y0, Bottom = b.Y1 });
            row.Blobs.Add(b);
        }
        // İ'nin noktası, Ğ'nin şapkası: kendi satırı değil, altındaki satırın parçasıdır.
        foreach (var r in rows.OrderBy(r => r.H).ToList())
        {
            var on = rows.Where(o => o != r && r.H <= 0.4 * o.H && Math.Max(o.Top - r.Bottom, r.Top - o.Bottom) <= 0.35 * o.H).OrderBy(o => Math.Max(o.Top - r.Bottom, r.Top - o.Bottom)).FirstOrDefault();
            if (on == null) continue;
            on.Blobs.AddRange(r.Blobs); rows.Remove(r);
        }
        var known = Words(words);
        var text = new List<string>();
        double sure = 1, good = 0; int total = 0;
        foreach (var r in rows.OrderBy(r => r.Top))
        {
            var (line, s, k, n) = Line(r, known);
            if (line.Length == 0) continue;
            text.Add(line); sure = Math.Min(sure, s); good += k; total += n;
        }
        return total < 2 ? null : new Seen(string.Join(" ", text), sure, good / total);
    }

    private static HashSet<string> Words(IEnumerable<string> more)
    {
        var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        return Common.Concat(more.SelectMany(m => m.Split(' ', '-', '/')).Select(m => m.Trim().ToUpper(tr))).Where(m => m.Length > 1 && m.All(c => Classes.IndexOf(c) is >= Digits and var i && i < Letters)).ToHashSet();
    }

    private static (string Text, double Sure, double Known, int Count) Line(Row r, HashSet<string> words)
    {
        Straighten(r);
        // Aynı sütunda üst üste duran parçalar tek harftir (İ, Ö, Ğ, :).
        var glyphs = new List<List<Blob>>();
        foreach (var b in r.Blobs.OrderBy(b => b.X0))
        {
            var last = glyphs.LastOrDefault();
            if (last != null && Math.Min(last.Max(o => o.X1), b.X1) - Math.Max(last.Min(o => o.X0), b.X0) >= 0.5 * Math.Min(last.Max(o => o.X1) - last.Min(o => o.X0), b.W)) last.Add(b);
            else glyphs.Add(new() { b });
        }
        var main = glyphs.Select(g => g.OrderByDescending(b => b.H).First()).ToList();
        int max = main.Max(b => b.H);
        var full = main.Where(b => b.H >= 0.55 * max).ToList();
        double baseline = full.Select(b => (double)b.Y1).OrderBy(y => y).ElementAt(full.Count / 2);
        var tops = full.Select(b => baseline - b.Y0).OrderByDescending(t => t).ToList();
        double cap = tops[tops.Count >= 4 ? 1 : 0];
        if (cap < 8 || glyphs.Count > 200) return ("", 1, 0, 0);

        double narrow = Math.Min(1.7, Math.Max(0.35, full.Select(b => (double)b.W).OrderBy(x => x).ElementAt(full.Count / 2) / (0.8 * cap)));
        float[] See(List<Blob> g) => Net.Run(Features(g, Bounds(g), baseline, cap));
        var p = new List<float[]>();
        for (int i = 0; i < glyphs.Count; i++)
        {
            p.Add(See(glyphs[i]));
            // Bazı yazı tiplerinde K iki parçadır: "I" ve "(" gibi görünür.
            if (i > 0 && Classes[Best(p[i])] == '(' && "IL1İ".IndexOf(Classes[Best(p[i - 1])]) >= 0 && Bounds(glyphs[i]).X0 - Bounds(glyphs[i - 1]).X1 < 0.2 * cap * narrow
                && glyphs[i - 1].Concat(glyphs[i]).ToList() is var both && See(both) is var q && Classes[Best(q)] == 'K')
            { glyphs[i - 1] = both; glyphs.RemoveAt(i); p.RemoveAt(i); p[--i] = q; continue; }
            // Kalın yazıda komşu harfler birbirine değebilir ("RA", "ET"): geniş ve tanınmayan parça bölünmeye çalışılır.
            var b = Bounds(glyphs[i]);
            if (glyphs.Count > 150 || b.X1 - b.X0 < cap * narrow || Firm(p[i]) > (b.X1 - b.X0 < 1.5 * cap * narrow ? 0.9 : 0.995)) continue;
            (double Score, List<Blob> L, List<Blob> R)? cut = null;
            for (int k = 1; k < 16; k++)
            {
                var (l, rr) = Cut(glyphs[i], b.X0 + (b.X1 - b.X0) * k / 16);
                if (l.Count == 0 || rr.Count == 0) continue;
                double s = Math.Min(Half(See(l)), Half(See(rr)));
                if (cut == null || s > cut.Value.Score) cut = (s, l, rr);
            }
            if (cut is not { } c || c.Score < 0.75 || c.Score < Firm(p[i])) continue;
            glyphs[i] = c.L; glyphs.Insert(i + 1, c.R); p[i] = See(c.L);
        }
        var box = glyphs.Select(Bounds).ToList();
        var gaps = Enumerable.Range(1, Math.Max(0, glyphs.Count - 1)).Select(i =>
        {
            // "1" iki yanında geniş boşluk taşır; o boşluk sözcük arası sanılmasın.
            double g = box[i].X0 - box[i - 1].X1;
            if (Best(p[i - 1]) == 1) g -= 0.2 * cap * narrow;
            if (Best(p[i]) == 1) g -= 0.13 * cap * narrow;
            return g;
        }).ToList();
        double usual = gaps.Count == 0 ? 0 : Math.Max(0, gaps.OrderBy(g => g).ElementAt(gaps.Count / 3));
        double space = Math.Max(0.3 * cap * narrow, 2 * usual);

        var text = new System.Text.StringBuilder();
        double sure = 1, good = 0;
        for (int a = 0; a < glyphs.Count;)
        {
            int b = a + 1; while (b < glyphs.Count && gaps[b - 1] <= space) b++;
            var (t, s, k) = Token(p.GetRange(a, b - a), words);
            if (text.Length > 0) text.Append(' ');
            text.Append(t); sure = Math.Min(sure, s); good += k; a = b;
        }
        return (System.Text.RegularExpressions.Regex.Replace(text.ToString(), @"(\d ?)M M\b", "$1MM"), sure, good, glyphs.Count);
    }

    private static (int X0, int X1, int Y0, int Y1) Bounds(List<Blob> g) => (g.Min(b => b.X0), g.Max(b => b.X1), g.Min(b => b.Y0), g.Max(b => b.Y1));

    private static Blob From(List<(int Y, int A, int B)> runs) => new() { Runs = runs, X0 = runs.Min(r => r.A), X1 = runs.Max(r => r.B), Y0 = runs.Min(r => r.Y), Y1 = runs.Max(r => r.Y) + 1 };

    private static (List<Blob> L, List<Blob> R) Cut(List<Blob> g, int x)
    {
        List<Blob> Side(IEnumerable<(int Y, int A, int B)> runs) { var l = runs.Where(r => r.B > r.A).ToList(); return l.Count == 0 ? new() : new() { From(l) }; }
        var all = g.SelectMany(b => b.Runs).ToList();
        return (Side(all.Select(r => (r.Y, r.A, Math.Min(r.B, x)))), Side(all.Select(r => (r.Y, Math.Max(r.A, x), r.B))));
    }

    /// <summary>Eğik (italik) satırı dikleştirir: harflerin toplam eni en dar olan eğim seçilir.</summary>
    private static void Straighten(Row r)
    {
        if (r.Blobs.Count > 200) return;
        double Total(double s) => r.Blobs.Sum(b => b.Runs.Max(q => q.B + s * q.Y) - b.Runs.Min(q => q.A + s * q.Y));
        var (slant, width) = new[] { 0.08, 0.14, 0.2, 0.26, 0.32 }.Select(s => (s, Total(s))).OrderBy(t => t.Item2).First();
        if (width > 0.96 * Total(0)) return;
        r.Blobs = r.Blobs.Select(b => From(b.Runs.Select(q => { int d = (int)Math.Round(slant * (q.Y - r.Top)); return (q.Y, q.A + d, q.B + d); }).ToList())).ToList();
    }

    // Tek başına bakılınca birbirinden ayrılmayan harf ve rakamlar; bilinen bir sözcüğün içinde fark etmez.
    private static double Firm(float[] p) { char b = Classes[Best(p)]; return Math.Max(p.Max(), Twins.Where(t => t.IndexOf(b) >= 0).Select(t => t.Sum(c => p[Classes.IndexOf(c)])).DefaultIfEmpty(0).Max()); }
    /// <summary>Bölünen parçanın yarısı gerçekten harf mi? Ortasından kesilen O'nun yarısı "(" gibi görünür, sayılmaz.</summary>
    private static double Half(float[] p) { int b = Best(p); return b >= Letters || "IL1İC".IndexOf(Classes[b]) >= 0 && p[b] < 0.98 ? 0 : Firm(p); }
    private static readonly string[] Twins = { "O0", "IL1/İ", "S5Ş", "B8", "Z2", "G6Ğ", "VY", "CÇ", "UÜ", "OÖ" };
    private static double InWord(float[] p, char c) => Math.Log(Math.Max(0.01, Math.Max(p[Classes.IndexOf(c)], 0.8 * Twins.Where(t => t.IndexOf(c) >= 0).SelectMany(t => t).Select(o => p[Classes.IndexOf(o)]).DefaultIfEmpty(0).Max())));

    private static int Best(float[] p) { int b = 0; for (int i = 1; i < p.Length; i++) if (p[i] > p[b]) b = i; return b; }

    /// <summary>
    /// Boşluksuz bir öbek ("70X50", "3MM", "FOLYO"): sayı, ölçü ve bilinen sözcüklerin en olası dizilişi.
    /// O ile 0, I ile 1 ancak yanındakilere bakılınca ayrılır.
    /// </summary>
    private static (string Text, double Sure, double Known) Token(List<float[]> p, HashSet<string> words)
    {
        int n = p.Count;
        double L(int i, int c) => Math.Log(Math.Max(1e-4, p[i][c]));
        // Son parçanın türü: 0 sayı, 1 sözcük, 2 serbest harf, 3 işaret, 4 ölçü çarpısı
        var best = new (double Score, string Text, double Sure, double Known)?[n + 1, 5];
        best[0, 3] = (0, "", 1, 0);
        void Offer(int to, int kind, double score, string text, double sure, double known) { if (best[to, kind] is not { } b || score > b.Score) best[to, kind] = (score, text, sure, known); }
        for (int i = 0; i < n; i++)
            for (int from = 0; from < 5; from++)
            {
                if (best[i, from] is not { } s) continue;
                // Rakamdan sonra gelen O sıfırdır, I birdir: birçok yazı tipinde aynı çizilirler.
                double D(int c) => Math.Max(p[i][c], from != 0 ? 0 : c == 0 ? 0.9 * p[i][Classes.IndexOf('O')] : c == 1 ? 0.9 * p[i][Classes.IndexOf('I')] : 0);
                int d = Enumerable.Range(0, Digits).OrderByDescending(D).First();
                // Rakamın güveni: öteki rakamlara ve harflere karşı.
                double rival = Enumerable.Range(0, Digits).Where(c => c != d).Max(D), own = D(d);
                Offer(i + 1, 0, s.Score + Math.Log(Math.Max(1e-4, own)) - (from == 2 ? 2 : 0), s.Text + (from == 1 ? " " : "") + Classes[d], Math.Min(s.Sure, own / (own + rival + 1e-6) * (own > 0.3 ? 1 : 0.5)), s.Known + 1);
                if (from == 0 && i + 1 < n) Offer(i + 1, 4, s.Score + Math.Max(L(i, Classes.IndexOf('X')), L(i, Classes.IndexOf('*'))), s.Text + "X", s.Sure, s.Known + 1);
                int mark = Enumerable.Range(Letters, Classes.Length - Letters).OrderByDescending(c => p[i][c]).First();
                Offer(i + 1, 3, s.Score + L(i, mark) - 0.1, s.Text + Classes[mark], s.Sure, s.Known + 0.5);
                int letter = Enumerable.Range(Digits, Letters - Digits).OrderByDescending(c => p[i][c]).First();
                Offer(i + 1, 2, s.Score + L(i, letter) - 0.8 - (from is 0 or 1 ? 2 : 0), s.Text + Classes[letter], s.Sure, s.Known);
                if (from == 2) continue;
                foreach (string word in words)
                {
                    // Bir harf eksik ya da fazla ayrılmış olabilir (birbirine değen harfler); yalnızca uzun sözcükte hoş görülür.
                    for (int skip = word.Length >= 6 ? -1 : 0; skip <= (word.Length >= 6 ? 1 : 0); skip++)
                    {
                        int len = word.Length + skip;
                        if (i + len > n || (i + len < n && from == 3 && i == 0 && len < 2)) continue;
                        double score = skip == 0 ? Enumerable.Range(0, len).Sum(k => InWord(p[i + k], word[k]))
                            : Enumerable.Range(0, Math.Min(len, word.Length) + 1).Max(cut => Enumerable.Range(0, len).Where(k => skip < 0 || k != cut).Sum(k => InWord(p[i + k], word[Math.Min(word.Length - 1, k < cut ? k : k - skip)]))) - 4;
                        if (score < -1.4 * word.Length || (from == 1 && word.Length < 4)) continue;
                        bool unit = word is "MM" or "CM" or "MT";
                        Offer(i + len, 1, s.Score + score * 0.8 - (from == 1 ? 1.5 : 0) + (word is "ADET" or "TANE" ? 1 : 0), s.Text + (from == 1 || (from == 0 && !unit) ? " " : "") + word, Math.Min(s.Sure, Math.Exp(score / word.Length) > 0.35 ? 1 : 0.6), s.Known + len);
                    }
                }
            }
        return Enumerable.Range(0, 5).Where(k => best[n, k] != null).Select(k => best[n, k]!.Value).OrderByDescending(b => b.Score).Select(b => (b.Text, b.Sure, b.Known)).First();
    }

    /// <summary>Harfin kutusu 20×20'ye indirilir (alan ortalaması); ek olarak eni, üstü ve altı büyük harf boyuna oranlanır.</summary>
    private static float[] Features(List<Blob> g, (int X0, int X1, int Y0, int Y1) b, double baseline, double cap)
    {
        int w = b.X1 - b.X0, h = b.Y1 - b.Y0;
        var f = new float[N * N + 4];
        double sx = (double)N / w, sy = (double)N / h;
        foreach (var (y, a, e) in g.SelectMany(o => o.Runs))
        {
            double y0 = (y - b.Y0) * sy, y1 = y0 + sy, x0 = (a - b.X0) * sx, x1 = (e - b.X0) * sx;
            for (int r = (int)y0; r < N && r < y1; r++)
            {
                double dy = Math.Min(y1, r + 1) - Math.Max(y0, r);
                for (int c = (int)x0; c < N && c < x1; c++) f[r * N + c] += (float)(dy * (Math.Min(x1, c + 1) - Math.Max(x0, c)));
            }
        }
        double width = w / cap, top = (baseline - b.Y0) / cap, low = (baseline - b.Y1) / cap;
        f[N * N] = (float)Math.Min(width, 2); f[N * N + 1] = (float)top; f[N * N + 2] = (float)low; f[N * N + 3] = (float)Math.Log(Math.Max(width / (top - low), 0.05));
        return f;
    }

    /// <summary>İki gizli katmanlı ağ; ağırlıklar bir bayta yuvarlanmış.</summary>
    private static class Net
    {
        private static readonly Lazy<(float[] W, float[] B, int In, int Out)[]> Layers = new(() =>
        {
            using var s = typeof(Sight).Assembly.GetManifestResourceStream("harf.bin") ?? throw new InvalidOperationException("harf.bin yok");
            using var r = new BinaryReader(s);
            return Enumerable.Range(0, 3).Select(_ =>
            {
                int a = r.ReadInt32(), b = r.ReadInt32();
                float k = r.ReadSingle();
                var w = r.ReadBytes(a * b).Select(x => (sbyte)x * k).ToArray();
                return (w, Enumerable.Range(0, b).Select(_ => r.ReadSingle()).ToArray(), a, b);
            }).ToArray();
        });

        public static float[] Run(float[] x)
        {
            for (int l = 0; l < 3; l++)
            {
                var (w, b, a, o) = Layers.Value[l];
                var y = (float[])b.Clone();
                for (int i = 0; i < a; i++) if (x[i] != 0) for (int j = 0; j < o; j++) y[j] += x[i] * w[i * o + j];
                if (l < 2) for (int j = 0; j < o; j++) y[j] = Math.Max(0, y[j]);
                x = y;
            }
            float m = x.Max();
            var e = x.Select(v => (float)Math.Exp(v - m)).ToArray();
            float sum = e.Sum();
            return e.Select(v => v / sum).ToArray();
        }
    }
}

/// <summary>CorelDRAW'un verdiği PNG'yi açar; Windows'un resim kitaplığına gerek kalmaz.</summary>
public static class Png
{
    /// <summary>Her noktanın beyazdan uzaklığı (0-255), saydam yerler beyaz sayılır. Desteklenmeyen biçimde null.</summary>
    public static (byte[] Ink, int W, int H)? Darkness(byte[] d)
    {
        if (d.Length < 33 || d[0] != 0x89 || d[1] != 0x50) return null;
        int Int(int i) => (d[i] << 24) | (d[i + 1] << 16) | (d[i + 2] << 8) | d[i + 3];
        int w = Int(16), h = Int(20), depth = d[24], kind = d[25];
        int channels = kind switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (d[28] != 0 || channels == 0 || w <= 0 || h <= 0 || (long)w * h > 60_000_000 || (depth < 8 && kind is not (0 or 3))) return null;
        byte[] palette = Array.Empty<byte>(), clear = Array.Empty<byte>();
        var data = new MemoryStream();
        for (int i = 8; i + 12 <= d.Length;)
        {
            int len = Int(i);
            string type = System.Text.Encoding.ASCII.GetString(d, i + 4, 4);
            if (len < 0 || i + 12L + len > d.Length) return null;
            if (type == "PLTE") palette = d.Skip(i + 8).Take(len).ToArray();
            else if (type == "tRNS") clear = d.Skip(i + 8).Take(len).ToArray();
            else if (type == "IDAT") data.Write(d, i + 8, len);
            else if (type == "IEND") break;
            i += 12 + len;
        }
        if (data.Length < 3) return null;
        data.Position = 2; // zlib başlığı
        int stride = (w * channels * depth + 7) / 8, bpp = Math.Max(1, channels * depth / 8);
        byte[] line = new byte[stride], before = new byte[stride], ink = new byte[w * h];
        try
        {
            using var z = new DeflateStream(data, CompressionMode.Decompress);
            for (int y = 0; y < h; y++)
            {
                int filter = z.ReadByte();
                for (int n = 0; n < stride;) { int got = z.Read(line, n, stride - n); if (got <= 0) return null; n += got; }
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= bpp ? line[i - bpp] : 0, b = before[i], c = i >= bpp ? before[i - bpp] : 0;
                    int add = filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => 0 };
                    line[i] = (byte)(line[i] + add);
                }
                for (int x = 0; x < w; x++)
                {
                    int At(int c) => depth == 8 ? line[x * channels + c] : depth == 16 ? line[(x * channels + c) * 2] : (line[x * depth / 8] >> (8 - depth - x * depth % 8)) & ((1 << depth) - 1);
                    int low, alpha = 255;
                    if (kind == 3)
                    {
                        int k = At(0);
                        if (k * 3 + 2 >= palette.Length) return null;
                        low = Math.Min(palette[k * 3], Math.Min(palette[k * 3 + 1], palette[k * 3 + 2]));
                        if (k < clear.Length) alpha = clear[k];
                    }
                    else if (channels >= 3) { low = Math.Min(At(0), Math.Min(At(1), At(2))); if (channels == 4) alpha = At(3); }
                    else { low = depth < 8 ? At(0) * 255 / ((1 << depth) - 1) : At(0); if (channels == 2) alpha = At(1); }
                    ink[y * w + x] = (byte)((255 - low) * alpha / 255);
                }
                (line, before) = (before, line);
            }
        }
        catch (InvalidDataException) { return null; }
        return (ink, w, h);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
