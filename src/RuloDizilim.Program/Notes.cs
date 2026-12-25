using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RuloDizilim.Program;

/// <summary>Çizimdeki kutu, santimetre; Y yukarı doğru artar.</summary>
public readonly record struct Box(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Top => Y + H;
    public double Area => W * H;
    /// <summary>Ortası içeride ve kendisi bundan belirgin büyük değil.</summary>
    public bool Holds(Box b) => b.X + b.W / 2 >= X && b.X + b.W / 2 <= Right && b.Y + b.H / 2 >= Y && b.Y + b.H / 2 <= Top && b.W <= W * 1.05 && b.H <= H * 1.05;
}

/// <summary>Grup dışında duran bir yazı ("2 ADET FOLYO BASKI").</summary>
public sealed record DrawnNote(int Page, Box Box, string Text)
{
    /// <summary>Doluysa yazı eğriye çevrilmişti, resminden okundu: 0-1 arası güven.</summary>
    public double? Eye { get; init; }
}

/// <summary>Bir grup için notlardan anlaşılan. Problem doluysa sonuç kendiliğinden kabul edilmez, sorulur.</summary>
/// <param name="Material">Problem doluyken de yazılır: ekranda yalnızca ipucu olarak gösterilir.</param>
public sealed record Reading(string? Material, int Quantity, string Text, string? Problem)
{
    /// <summary>Adet notta sayıyla yazıyor.</summary>
    public bool Counted { get; init; }
    /// <summary>Kendi yazısı yok, yakındaki bir yazıdan kesin olmayarak çıkarıldı.</summary>
    public bool Guess { get; init; }
    /// <summary>Notların en az biri yazı değil çizimdi, resminden okundu.</summary>
    public bool ByEye { get; init; }
    /// <summary>Yalnızca bu parça için yazılan ("8 ADET").</summary>
    public string Own { get; init; } = "";
    /// <summary>Birkaç parçanın ortak başlığı ("31 ADET - 70X50 - FOLYO").</summary>
    public string Shared { get; init; } = "";
    /// <summary>Parçaya en yakın duran kendi notunun çizimdeki üst noktası; yoksa null.</summary>
    public double? Top { get; init; }
    public static readonly Reading None = new(null, 1, "", null);
}

/// <summary>
/// Tasarımcının parçanın üstüne yazdığı notu okur. Emin olunmayan her durumda (iki malzeme, tutmayan ölçü ya da adet)
/// tahmin yapılmaz, operatöre sorulur.
/// </summary>
public static class Notes
{
    public sealed record Name(string Material, string Text);
    public sealed record Result(List<Reading> Readings, List<string> Orphans);

    /// <param name="Each">"5'er adet", "her birinden 5 adet": sayı toplam değil, parça başınadır.</param>
    /// <param name="Unclear">Adet yazıyor ama kaç olduğu anlaşılmıyor.</param>
    private sealed record Parsed(HashSet<string> Materials, int? Quantity, bool Each, bool Unclear, List<(double A, double B, string Unit)> Sizes, bool Cancelled)
    {
        public bool Heads => Materials.Count > 0 || Cancelled;
        /// <summary>"5 mm dekota üzeri": baskının neye yapıştırılacağı.</summary>
        public bool Backed { get; init; }
    }

    // Baskı malzemesi değil, baskıdan sonra gerekenler. Sure: günlük bir sözcük değil, tek başına da yeterli; ötekiler ancak kalınlık ya da "üzeri" ile sayılır.
    private static readonly (string Pattern, string Name, bool Sure)[] Boards =
    {
        ("de[kc]ota", "dekota", true), ("fore(?:x|ks)", "foreks", true), ("pleksi", "pleksi", true), ("(?:aluminyum |alu )?kompozit", "kompozit", true), ("foto ?blok", "fotoblok", true),
        ("foam(?: ?board)?", "foam", false), ("kopuk", "köpük", false), ("strafor", "strafor", false), ("mdf", "mdf", false), ("sunta", "sunta", false), ("ahsap", "ahşap", false), ("galvaniz", "galvaniz", false), ("sac", "sac", false), ("cam", "cam", false), ("karton", "karton", false), ("miknatis|magnet", "mıknatıs", false)
    };
    private static readonly (Regex Pattern, string Name)[] Finishes =
    {
        (new(@"\b(?:laminasyon|selefon)(?!s[iu]z)(?!\w* (?:yok|olmayacak|istemiyor))", RegexOptions.CultureInvariant), "laminasyon"), (new(@"\bkus ?gozu(?!s[iu]z)(?!\w* (?:yok|olmayacak|istemiyor))", RegexOptions.CultureInvariant), "kuşgözü")
    };
    private static readonly (Regex Pattern, string Name, bool Sure)[] BoardWords = Boards.Select(b => (new Regex(
        @"(?:(?<![\d.,]|[x*×] ?)(\d{1,2}(?:[.,]\d)?) ?(mm|cm) ?(?:lik )?(?:beyaz |siyah |seffaf )?)?\b(?:" + b.Pattern + @")(?!s[iu]z)(?:glas)?(?:ya|ye|yi|li|a|e|i)?\b(?! (?:yok|olmayacak|istemiyor))(?: (\d{1,2}(?:[.,]\d)?) ?(mm|cm)\b(?! ?[x*×]))?( uzer)?", RegexOptions.CultureInvariant), b.Name, b.Sure)).ToArray();

    /// <summary>Notta baskıdan sonrası için yazanlar: "5 mm dekota üzerine", "laminasyon", "kuşgözü".</summary>
    public static List<string> After(string text)
    {
        string t = Plain(text);
        var list = new List<string>();
        foreach (var (pattern, name, sure) in BoardWords)
            foreach (Match m in pattern.Matches(t))
            {
                int thick = m.Groups[1].Success ? 1 : m.Groups[3].Success ? 3 : 0;
                if (sure || thick > 0 || m.Groups[5].Success) list.Add((thick > 0 ? $"{m.Groups[thick].Value.Replace('.', ',')} {m.Groups[thick + 1].Value} " : "") + name + " üzerine");
            }
        list.AddRange(Finishes.Where(f => f.Pattern.IsMatch(t)).Select(f => f.Name));
        return list.Distinct().ToList();
    }

    /// <summary>Dosyanın yazılarından: hangi malzemeler ve baskıdan sonra neler gerekiyor.</summary>
    public static (List<string> Materials, List<string> After) Summary(IEnumerable<string> texts, IReadOnlyList<Name> names)
    {
        var notes = texts.Where(t => IsNote(t, names)).Select(t => (Text: t, P: Parse(t, names))).Where(n => !n.P.Cancelled).ToList();
        return (notes.SelectMany(n => n.P.Materials).Distinct().ToList(), notes.SelectMany(n => After(n.Text)).Distinct().ToList());
    }

    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Regex Adet = new(@"(?<![\d.,x])(\d{1,2}\.\d{3}|\d{1,4}) ?(['’]? ?(?:er|ar|ser))? ?(?:adet|adt|ad|tane)\b", RegexOptions.CultureInvariant);
    // "ADET: 5"; ardından ölçü geliyorsa adet değildir ("adet 50x70").
    private static readonly Regex AdetSonra = new(@"\b(?:adet|adt|tane) ?=? ?(\d{1,2}\.\d{3}|\d{1,4})(?![\d.,]| ?(?:x|\*|×|cm|mm|m\b|metre))", RegexOptions.CultureInvariant);
    private static readonly Regex AdetSozu = new(@"\b(?:adet|tane)\b", RegexOptions.CultureInvariant), HerBiri = new(@"\b(?:her ?bir|hepsinden|herbirinden)", RegexOptions.CultureInvariant);
    private static readonly Regex Olcu = new(@"(?<![\d.,])(\d{1,5}(?:[.,]\d{1,2})?) ?(cm|mm|mt|metre|m)? ?[x*×] ?(\d{1,5}(?:[.,]\d{1,2})?) ?(cm|mm|mt|metre|m)?(?![a-z0-9])", RegexOptions.CultureInvariant);
    private static readonly Regex Iptal = new(@"\b(iptal|basilmayacak|basilmasin|baski yapilmayacak|baski yok|montaj gorsel)", RegexOptions.CultureInvariant);

    /// <summary>Küçük harf, Türkçe harfler sadeleşmiş, boşluklar tek.</summary>
    public static string Plain(string s)
    {
        var b = new StringBuilder();
        foreach (char c in s.ToLower(Tr).Replace('ı', 'i').Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            b.Append(char.IsWhiteSpace(c) || c is '-' or '_' or '/' or '+' or '(' or ')' or ':' ? ' ' : c);
        }
        return Regex.Replace(b.ToString(), " +", " ").Trim();
    }

    private static Parsed Parse(string text, IReadOnlyList<Name> names)
    {
        string t = Plain(text);
        var hits = new List<(int Start, int End, string Material)>();
        foreach (var n in names)
        {
            string p = Plain(n.Text);
            if (p.Length < 2) continue;
            for (int i = t.IndexOf(p, StringComparison.Ordinal); i >= 0; i = t.IndexOf(p, i + 1, StringComparison.Ordinal))
                if (i == 0 || !char.IsLetterOrDigit(t[i - 1])) hits.Add((i, i + p.Length, n.Material));
        }
        // "Avrupa branda" tanımlıysa içindeki "branda" ayrıca sayılmaz.
        var kept = hits.Where(h => !hits.Any(o => o.Start <= h.Start && o.End >= h.End && o.End - o.Start > h.End - h.Start));
        double D(string s) => double.Parse(s.Replace(',', '.'), CultureInfo.InvariantCulture);
        var sizes = Olcu.Matches(t).Cast<Match>().Select(m => (D(m.Groups[1].Value), D(m.Groups[3].Value), m.Groups[4].Success ? m.Groups[4].Value : m.Groups[2].Value)).ToList();
        var found = Adet.Matches(t).Cast<Match>().ToList();
        bool each = found.Any(m => m.Groups[2].Success) || HerBiri.IsMatch(t);
        if (found.Count == 0) found = AdetSonra.Matches(t).Cast<Match>().ToList();
        var counts = found.Select(m => int.Parse(m.Groups[1].Value.Replace(".", ""), CultureInfo.InvariantCulture)).Where(n => n > 0).ToList();
        int? quantity = counts.Count == 1 ? counts[0] : null;
        return new Parsed(kept.Select(h => h.Material).ToHashSet(), quantity, each, quantity == null && AdetSozu.IsMatch(t), sizes, Iptal.IsMatch(t))
        { Backed = BoardWords.Any(b => b.Pattern.Matches(t).Cast<Match>().Any(m => m.Groups[1].Success || m.Groups[3].Success || m.Groups[5].Success)) };
    }

    /// <summary>Bu yazı bir iş notuna benziyor mu? (Bütünü yazıdan oluşan gruplar için.)</summary>
    public static bool LooksLikeNote(string text, IReadOnlyList<Name> names)
    {
        var p = Parse(text, names);
        return p.Quantity != null || p.Sizes.Count > 0 || (p.Materials.Count > 0 && Plain(text).Contains(' '));
    }

    /// <summary>
    /// Baskı notu mu, tasarımın yazısı mı? Malzeme adı geçen ya da yalnızca adet ve ölçü yazan yazı nottur;
    /// "1 ADET DÖNER 95 TL" tasarımın kendi yazısıdır.
    /// </summary>
    public static bool IsNote(string text, IReadOnlyList<Name> names)
    {
        var p = Parse(text, names);
        if (p.Heads || p.Backed) return true;
        if (p.Quantity == null && p.Sizes.Count == 0) return false;
        string left = Olcu.Replace(AdetSonra.Replace(Adet.Replace(Plain(text), " "), " "), " ");
        return !Regex.IsMatch(Regex.Replace(left, @"\b(?:baski|baskilar|basilacak|cm|mm|olcu|net|her|bir|birinden|herbirinden|hepsinden|toplam)\b", " "), "[a-z0-9]");
    }

    /// <summary>Dosya adındaki malzeme ve adet: "İSG LEVHALARI - 70X50 - 31 ADET". Yalnızca ipucu ve karşılaştırma içindir.</summary>
    public static (string? Material, int? Quantity) FromFileName(string name, IReadOnlyList<Name> names)
    {
        var p = Parse(name, names);
        return (p.Materials.Count == 1 ? p.Materials.First() : null, p.Each ? null : p.Quantity);
    }

    public static bool SizeWritten(string text, Box box, IReadOnlyList<Name> names) => Parse(text, names).Sizes.Any(s => SizeFits(s, box));

    private static bool SizeFits((double A, double B, string Unit) s, Box g)
    {
        double[] scales = s.Unit switch { "cm" => new[] { 1.0 }, "mm" => new[] { 0.1 }, "" => new[] { 1, 100, 0.1 }, _ => new[] { 100.0 } };
        bool Near(double want, double have) => Math.Abs(want - have) <= Math.Max(1, want * 0.02);
        return scales.Any(k => (Near(s.A * k, g.W) && Near(s.B * k, g.H)) || (Near(s.A * k, g.H) && Near(s.B * k, g.W)));
    }

    /// <summary>
    /// Notları işlere dağıtır. Yazı tek bir işin üstündeyse onundur; yan yana duran işlerin üstünde tek başlık varsa ("FOLYO BASKI")
    /// başlık, kendi yazısı olmayan komşulara ve alt sıralara da geçer. Emin olunmayanda malzeme ipucu olarak kalır, sorulur.
    /// </summary>
    /// <param name="photos">Yalnızca fotoğraftan oluşan işler: montaj görseli olabilirler.</param>
    public static Result Read(IReadOnlyList<(int Page, Box Box)> groups, IReadOnlyList<DrawnNote> notes, IReadOnlyList<Name> names, IReadOnlyList<bool>? photos = null)
    {
        var parsed = notes.Select(n => Parse(n.Text, names)).ToList();
        bool Photo(int g) => photos != null && photos[g];
        // Yakından uzağa: işin üstüne basılmış not, sonra üstündeki satırlar.
        var of = groups.Select(g => Inside(g, groups, notes, parsed)).ToList();
        var written = of.Select(l => l.Count > 0).ToList();
        for (int g = 0; g < groups.Count; g++) of[g].AddRange(Above(groups[g], groups, notes).Where(n => !of[g].Contains(n)));
        var direct = notes.Select((_, n) => Enumerable.Range(0, groups.Count).Where(g => of[g].Contains(n)).ToList()).ToList();
        var heads = groups.Select((_, g) => of[g].Any(n => parsed[n].Heads)).ToList();

        var from = Spread(groups, notes, parsed, direct, heads);
        var section = notes.Select((_, n) => direct[n].Concat(Enumerable.Range(0, groups.Count).Where(g => from[g]?.Note == n && !from[g]!.Left && from[g]!.Near && !Photo(g))).ToList()).ToList();

        // "6 ADET" yazısı yan yana 6 eş parçanın yalnızca ilkinin üstünde durabilir; o zaman her biri 1 tanedir.
        var run = new Dictionary<int, List<int>>();
        for (int n = 0; n < notes.Count; n++)
            if (parsed[n] is { Quantity: > 1, Each: false } && direct[n].Count == 1) run[n] = Run(direct[n][0], groups, of, parsed, n);
        var inRun = run.Where(r => r.Value.Count == parsed[r.Key].Quantity).SelectMany(r => r.Value.Select(g => (g, n: r.Key))).GroupBy(x => x.g).ToDictionary(x => x.Key, x => x.First().n);

        // Ortak başlıktaki adet parça sayısını tutuyor mu? Parçaların kendi adetleri yazıyorsa toplamı sonda karşılaştırılır.
        bool OwnCount(int g) => of[g].Any(n => parsed[n].Quantity != null && direct[n].Count == 1);
        bool Fair(int n) => section[n].Count == parsed[n].Quantity || section[n].Any(OwnCount);

        // Başlığın altındaki ya da üstündeki "5 MM DEKOTA ÜZERİ" satırı, başlığın geçtiği bütün işler içindir.
        var beside = notes.Select((a, n) => Enumerable.Range(0, notes.Count).Where(m => m != n && parsed[m].Backed && !parsed[m].Heads && notes[m].Page == a.Page && Overlap(a.Box, notes[m].Box) >= 0.3
            && Math.Max(a.Box.Y - notes[m].Box.Top, notes[m].Box.Y - a.Box.Top) <= 2 * Math.Max(a.Box.H, notes[m].Box.H)).ToList()).ToList();

        var list = new List<Reading>();
        for (int g = 0; g < groups.Count; g++)
        {
            var own = of[g];
            var box = groups[g].Box;
            var problems = new List<string>();
            var link = from[g];
            // Adedi yazan not tek işin üstündeyse o işindir; komşuya ancak sayı tutuyorsa geçer.
            bool Counts(int n) => parsed[n].Quantity == null || parsed[n].Each || inRun.ContainsKey(g) || own.Any(o => parsed[o].Quantity != null) || (direct[n].Count > 1 && Fair(n));
            bool Sized(int n) => parsed[n].Sizes.Count == 0 || parsed[n].Sizes.Any(s => SizeFits(s, box));
            // Başlığın solunda kalan, çok uzaktaki ya da başkasının notunun yanındaki fotoğraf montaj görselidir.
            if (link != null && Photo(g) && (link.Left || !link.Near || !Counts(link.Note) || !Sized(link.Note))) link = null;
            if (own.Count == 0 && link == null) { list.Add(Reading.None); continue; }

            string? material = null;
            bool guess = false;
            var lines = own.OrderByDescending(n => notes[n].Box.Top).Select(n => notes[n].Text).ToList();
            if (link != null)
            {
                int n = link.Note;
                var p = parsed[n];
                lines.Insert(0, notes[n].Text);
                lines.AddRange(beside[n].Where(m => !own.Contains(m)).Select(m => notes[m].Text));
                if (p.Materials.Count == 1) material = p.Materials.First(); else problems.Add("Notta birden fazla malzeme yazıyor.");
                bool photo = Photo(g) && !direct[n].Any(Photo);
                if (link.Left || !link.Near || link.Rival || photo || !Counts(n) || !Sized(n))
                { guess = true; problems.Add($"Üstünde kendi yazısı yok. Yakınında “{notes[n].Text}” yazıyor."); }
            }
            else
            {
                // En yakın yazı geçerlidir; daha uzaktaki, birkaç işin ortak başlığıysa çelişki sayılmaz.
                var said = own.Where(n => parsed[n].Materials.Count > 0).ToList();
                var all = said.Where((n, i) => i == 0 || direct[n].Count == 1).SelectMany(n => parsed[n].Materials).ToHashSet();
                if (all.Count > 1) problems.Add("Notta birden fazla malzeme yazıyor.");
                else if (all.Count == 1) material = all.First();
            }
            if (written[g]) problems.Add($"İşin üstündeki “{notes[own[0]].Text}” yazısı not sayıldı, baskıda çıkmaz.");

            var mine = own.SelectMany(n => parsed[n].Sizes).ToList();
            if (mine.Count > 0 && !mine.Any(s => SizeFits(s, box)))
                problems.Add(Sistem.Tr($"Notta {mine[0].A:0.##}×{mine[0].B:0.##} yazıyor, çizim {box.W:0.##}×{box.H:0.##} cm."));

            // Adet: önce yalnızca bu işin üstündeki sayı, yoksa ortak başlıktaki.
            int quantity = 1;
            var single = own.Where(n => parsed[n].Quantity != null && direct[n].Count == 1).ToList();
            var common = own.Where(n => parsed[n].Quantity != null && direct[n].Count > 1).ToList();
            if (link != null && parsed[link.Note].Quantity != null) common.Add(link.Note);
            bool counted = single.Count + common.Count > 0;
            if (inRun.TryGetValue(g, out int row))
            {
                counted = true;
                if (run[row].Any(o => !Alike(groups[o].Box, box))) problems.Add($"Notta {parsed[row].Quantity} adet yazıyor, yan yana {run[row].Count} ayrı parça var.");
            }
            else if (single.Count > 1) problems.Add("Notta birden fazla adet yazıyor.");
            else if (single.Count == 1) quantity = parsed[single[0]].Quantity!.Value;
            else if (common.Count > 0)
            {
                // "3 ADET" yazısının altında 3 parça çizilmişse her biri 1 tanedir.
                var p = parsed[common[0]];
                int q = p.Quantity!.Value, drawn = section[common[0]].Count;
                if (p.Each) quantity = q;
                else if (!Fair(common[0]) && link == null) problems.Add($"Notta {q} adet yazıyor, altında {drawn} parça var.");
            }
            else if (own.Any(n => parsed[n].Unclear)) problems.Add("Notta adet yazıyor ama kaç olduğu anlaşılmıyor.");

            var used = link == null ? own : own.Append(link.Note).Concat(beside[link.Note]).ToList();
            var apart = own.Where(n => section[n].Count < 2 && n != link?.Note).OrderByDescending(n => notes[n].Box.Top).ToList();
            int weak = used.FindIndex(n => notes[n].Eye < 0.8);
            if (weak >= 0) problems.Add($"“{notes[used[weak]].Text}” yazısı resimden okundu, tam seçilemedi. Resimle karşılaştır.");

            if (own.Any(n => parsed[n].Cancelled)) material = Cli.InputFiles.NotPrinted;
            list.Add(new Reading(material, quantity, string.Join(" / ", lines), problems.Count > 0 ? string.Join(" ", problems) : null) { Counted = counted, Guess = guess, ByEye = used.Any(n => notes[n].Eye != null), Top = apart.Count > 0 ? apart.Max(n => notes[n].Box.Top) : null,
                Own = string.Join(" / ", apart.Select(n => notes[n].Text)), Shared = string.Join(" / ", used.Where(n => !apart.Contains(n)).Distinct().Select(n => notes[n].Text)) });
        }
        for (int n = 0; n < notes.Count; n++)
        {
            if (parsed[n] is not { Quantity: { } q, Each: false } || section[n].Count < 2 || direct[n].Count == 1 || !section[n].Any(OwnCount)) continue;
            int sum = section[n].Sum(g => list[g].Quantity);
            if (sum == q) continue;
            foreach (int g in section[n]) list[g] = list[g] with { Problem = $"{list[g].Problem} Ortak yazıda {q} adet yazıyor, parçaların toplamı {sum}.".Trim() };
        }
        var orphans = notes.Where((_, n) => direct[n].Count == 0 && from.All(f => f == null || (f.Note != n && !beside[f.Note].Contains(n))) && (parsed[n].Materials.Count > 0 || parsed[n].Backed) && !parsed[n].Cancelled && notes[n].Text.Length <= 200)
            .Select(n => n.Text).Distinct().ToList();
        return new Result(list, orphans);
    }

    /// <param name="Left">İş, başlığın başladığı yerin solunda kalıyor.</param>
    /// <param name="Near">Başlığın altındaki işlere bitişik sayılacak kadar yakın.</param>
    /// <param name="Rival">Başka malzemeli bir başlık da neredeyse aynı yakınlıkta.</param>
    private sealed record Link(int Note, bool Left, bool Near, double Cost, bool Rival);

    /// <summary>Kendi malzeme yazısı olmayan işlere, en yakın başlığı komşudan komşuya taşır.</summary>
    private static Link?[] Spread(IReadOnlyList<(int Page, Box Box)> groups, IReadOnlyList<DrawnNote> notes, List<Parsed> parsed, List<List<int>> direct, List<bool> heads)
    {
        var link = new Link?[groups.Count];
        var best = new Link?[groups.Count];                                       // şimdiye kadarki en yakın başlık
        var costs = groups.Select(_ => new Dictionary<string, double>()).ToList(); // malzeme → en yakın başlığının uzaklığı
        var key = parsed.Select(p => string.Join("|", p.Materials.OrderBy(m => m))).ToList();
        void Offer(int g, Link l)
        {
            if (!l.Left && !(costs[g].TryGetValue(key[l.Note], out double c) && c <= l.Cost)) costs[g][key[l.Note]] = l.Cost;
            if (link[g] == null && (best[g] is not { } b || (l.Left, l.Cost).CompareTo((b.Left, b.Cost)) < 0)) best[g] = l;
        }
        double Tolerance(Box b) => Math.Max(1, b.H * 0.05);
        // İki sıranın arasında başka bir başlık varsa üst sıranın başlığı alta geçmez.
        bool Between(int page, double upper, Box b, int not) => Enumerable.Range(0, notes.Count).Any(m => m != not && parsed[m].Heads && notes[m].Page == page
            && notes[m].Box.Y >= b.Top - Tolerance(b) && notes[m].Box.Top <= upper + Tolerance(b) && notes[m].Box.X <= b.Right);
        bool Beside(Box a, Box x) => Math.Min(a.Top, x.Top) - Math.Max(a.Y, x.Y) >= 0.3 * Math.Min(a.H, x.H) || Math.Abs(a.Top - x.Top) <= 0.1 * Math.Max(a.H, x.H);
        // Yazı bir sıranın mı başlığı, yoksa tek işin mi? Tek işinse alttaki yazısız iş kendiliğinden ona katılmaz.
        var wide = notes.Select((_, n) => direct[n].Count > 1 || direct[n].Any(g => Enumerable.Range(0, groups.Count).Any(o => o != g && !heads[o] && groups[o].Page == groups[g].Page && Beside(groups[g].Box, groups[o].Box)
            && Math.Max(groups[o].Box.X - groups[g].Box.Right, groups[g].Box.X - groups[o].Box.Right) <= Math.Max(30, groups[g].Box.W)))).ToList();
        void Reach(int note, Box a, bool near, double cost, int page, int skip)
        {
            for (int b = 0; b < groups.Count; b++)
            {
                if (b == skip || heads[b] || groups[b].Page != page) continue;
                var x = groups[b].Box;
                double dx = Math.Max(0, Math.Max(x.X - a.Right, a.X - x.Right)), dy = Math.Max(0, a.Y - x.Top);
                bool beside = Beside(a, x);
                bool below = x.Top <= a.Y + Tolerance(x) && Overlap(a, x) > 0 && !Between(page, a.Y, x, note);
                if (!beside && !below) continue;
                // Başlığın üstünde kalan iş onun değildir.
                if (x.Top > notes[note].Box.Y + Math.Max(Tolerance(x), notes[note].Box.H * 0.3)) continue;
                double step = beside ? dx : 3 * dy;
                bool close = beside ? dx <= Math.Max(30, Math.Max(a.W, x.W)) : wide[note] && dy <= Math.Max(30, Math.Max(a.H, x.H));
                Offer(b, new Link(note, x.Right <= notes[note].Box.X, near && close, cost + step + 0.01, false));
            }
        }
        for (int n = 0; n < notes.Count; n++)
        {
            if (parsed[n].Materials.Count == 0 || parsed[n].Cancelled) continue;
            foreach (int g in direct[n]) Reach(n, groups[g].Box, true, 0, notes[n].Page, g);
            if (direct[n].Count > 0) continue;
            // Hiçbir işe değmeyen başlık: altındaki en yakın sıraya bakılır ama kesin sayılmaz.
            var b = notes[n].Box;
            var under = Enumerable.Range(0, groups.Count).Where(g => groups[g].Page == notes[n].Page && !heads[g] && groups[g].Box.Top <= b.Y + b.H * 0.3 && groups[g].Box.Right > b.X && !Between(notes[n].Page, b.Y, groups[g].Box, n))
                .OrderByDescending(g => groups[g].Box.Top).ToList();
            foreach (int g in under.Where(g => groups[g].Box.Top >= groups[under[0]].Box.Top - 0.1 * groups[under[0]].Box.H))
                Offer(g, new Link(n, false, false, 3 * (b.Y - groups[g].Box.Top), false));
        }
        while (true)
        {
            int g = -1;
            for (int i = 0; i < best.Length; i++)
                if (link[i] == null && best[i] is { } x && (g < 0 || (x.Left, x.Cost).CompareTo((best[g]!.Left, best[g]!.Cost)) < 0)) g = i;
            if (g < 0) break;
            var l = link[g] = best[g]!;
            Reach(l.Note, groups[g].Box, l.Near, l.Cost, groups[g].Page, g);
        }
        return link.Select((l, g) => l == null ? null : l with { Rival = costs[g].Any(c => c.Key != key[l.Note] && c.Value <= l.Cost * 1.3 + 1) }).ToArray();
    }

    private static bool Alike(Box a, Box b) => Math.Abs(a.W - b.W) <= 0.2 && Math.Abs(a.H - b.H) <= 0.2;

    /// <summary>Aynı sırada, başka adet ya da malzeme yazısı olmayan komşular; kendisi dahil.</summary>
    private static List<int> Run(int g, IReadOnlyList<(int Page, Box Box)> groups, List<List<int>> of, List<Parsed> parsed, int note)
    {
        var a = groups[g].Box;
        var row = Enumerable.Range(0, groups.Count).Where(o => o != g && groups[o].Page == groups[g].Page && groups[o].Box.X >= a.X
            && Math.Abs(groups[o].Box.Top - a.Top) <= 0.1 * Math.Max(a.H, groups[o].Box.H)).OrderBy(o => groups[o].Box.X).ToList();
        var run = new List<int> { g };
        double right = a.Right;
        foreach (int o in row)
        {
            if (of[o].Any(n => n != note && (parsed[n].Quantity != null || parsed[n].Heads) && !of[g].Contains(n)) || groups[o].Box.X - right > Math.Max(30, a.W)) break;
            run.Add(o); right = Math.Max(right, groups[o].Box.Right);
        }
        return run;
    }

    /// <summary>Not, işin üst kenarının hemen üstünde mi?</summary>
    public static bool Over(Box note, Box job) => Overlap(note, job) >= 0.3 && note.Y >= job.Top - note.H * 0.3 && note.Y - job.Top <= Math.Max(5, 4 * note.H);

    /// <summary>İşin üstüne basılmış notlar; iç içe işlerde en küçüğe aittir.</summary>
    private static List<int> Inside((int Page, Box Box) g, IReadOnlyList<(int Page, Box Box)> groups, IReadOnlyList<DrawnNote> notes, List<Parsed> parsed) =>
        Enumerable.Range(0, notes.Count).Where(n => notes[n].Page == g.Page && (parsed[n].Heads || parsed[n].Backed || parsed[n].Quantity != null) && g.Box.Holds(notes[n].Box) && notes[n].Box.Y < g.Box.Top - notes[n].Box.H * 0.3
            && !groups.Any(o => o != g && o.Page == g.Page && o.Box.Area < g.Box.Area && (o.Box.Holds(notes[n].Box) || (g.Box.Holds(o.Box) && Over(notes[n].Box, o.Box))))).ToList();

    /// <summary>Grubun hemen üstündeki yazılar; alt alta birkaç satır olabilir. Araya başka bir grup girerse o yazı bu grubun değildir.</summary>
    private static List<int> Above((int Page, Box Box) g, IReadOnlyList<(int Page, Box Box)> groups, IReadOnlyList<DrawnNote> notes)
    {
        var found = new List<int>();
        double top = g.Box.Top;
        foreach (int n in Enumerable.Range(0, notes.Count).Where(n => notes[n].Page == g.Page && Overlap(notes[n].Box, g.Box) >= 0.3
                     && notes[n].Box.Y >= g.Box.Top - notes[n].Box.H * 0.3).OrderBy(n => notes[n].Box.Y))
        {
            var b = notes[n].Box;
            if (b.Y - top > Math.Max(5, 4 * b.H)) break;
            if (groups.Any(o => o != g && o.Page == g.Page && Overlap(b, o.Box) >= 0.3 && o.Box.Top <= b.Y + b.H * 0.3 && o.Box.Top > g.Box.Top + b.H
                    && Overlap(o.Box, g.Box) > 0)) break;
            found.Add(n);
            top = Math.Max(top, b.Top);
        }
        return found;
    }

    /// <summary>Yatay örtüşmenin dar olana oranı.</summary>
    private static double Overlap(Box a, Box b)
    {
        double w = Math.Min(a.W, b.W);
        return w <= 0 ? 0 : Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) / w;
    }
}
