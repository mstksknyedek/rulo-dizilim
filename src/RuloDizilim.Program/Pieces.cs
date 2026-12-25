namespace RuloDizilim.Program;

public enum Kind { Group, Shape, Photo, Text }

/// <summary>Sayfanın en üst düzeyindeki bir nesne.</summary>
/// <param name="Photo">Resim, ya da yalnızca resimden oluşan grup.</param>
/// <param name="Empty">Dolgusu olmayan, yalnızca çizgiden oluşan şekil.</param>
public sealed record Thing(int Page, Box Box, Kind Kind, string Text = "", bool Photo = false, bool Empty = false)
{
    /// <summary><see cref="DrawnNote.Eye"/></summary>
    public double? Eye { get; init; }
}

/// <summary>Birlikte basılacak nesneler. Main: adı ve sayfası kullanılan nesne; Parts: onunla birlikte seçilecek ötekiler.</summary>
/// <param name="Leftover">Baskı yazısı bulunamadı: basılmaz ama resmiyle gösterilir.</param>
public sealed record Piece(int Main, List<int> Parts, Box Box, bool Photo, bool Leftover, string? Doubt);

/// <summary>
/// Sayfaya bakan bir insan gibi, nelerin tek parça olduğunu bulur. Tasarımcı her işi gruplamaz: renk verilmiş bir kare, oval,
/// özel kesim ya da tek başına bir resim de baskı olabilir. Hiçbir nesne sessizce atılmaz; listeye girmeyen küçükler sayılır.
/// </summary>
public static class Pieces
{
    private const int MostLeftovers = 150;

    /// <param name="Notes">Parça değil not sayılan yazılar.</param>
    /// <param name="Dropped">Listeye girmeyen nesneler (yazılar hariç).</param>
    public sealed record Result(List<Piece> List, List<int> Notes, int Dropped);

    private static double Shared(Box a, Box b)
    {
        double w = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X), h = Math.Min(a.Top, b.Top) - Math.Max(a.Y, b.Y), small = Math.Min(a.Area, b.Area);
        return w < 0 || h < 0 ? 0 : small > 0 ? w * h / small : 1;
    }

    private static double Short(Box b) => Math.Min(b.W, b.H);

    public static Box Union(IEnumerable<Box> boxes)
    {
        var l = boxes.ToList();
        double x = l.Min(b => b.X), y = l.Min(b => b.Y);
        return new Box(x, y, l.Max(b => b.Right) - x, l.Max(b => b.Top) - y);
    }

    private sealed class Build
    {
        public List<int> All = new();
        public bool Grouped, Lettering;
        public string? Doubt;
        public Box Box;
    }

    public static Result Find(IReadOnlyList<Thing> t, IReadOnlyList<Notes.Name> names)
    {
        var every = Enumerable.Range(0, t.Count).ToList();
        var texts = every.Where(i => t[i].Kind == Kind.Text).ToList();
        var groups = every.Where(i => t[i].Kind == Kind.Group).ToList();
        var loose = every.Where(i => t[i].Kind is Kind.Shape or Kind.Photo).ToList();
        var note = texts.Where(i => Notes.IsNote(t[i].Text, names)).ToHashSet();
        bool Holds(int a, int b) => a != b && t[a].Page == t[b].Page && t[a].Box.Holds(t[b].Box);
        bool HasNoteAbove(int i) => note.Any(n => t[n].Page == t[i].Page && Notes.Over(t[n].Box, t[i].Box));

        // İşleri notlarıyla birlikte içine alan nesne iş değil, sayfa ya da bölüm çerçevesidir.
        var solid = groups.Concat(loose).ToList();
        var frames = loose.Where(l =>
        {
            var inside = solid.Where(s => Holds(l, s)).ToList();
            if (note.Any(n => Holds(l, n) && inside.Any(s => Notes.Over(t[n].Box, t[s].Box)))) return true;
            // Boş çerçevenin içinde birbirinden ayrı birkaç parça varsa o da yalnızca çevreler.
            return t[l].Empty && inside.Count(s => !inside.Any(o => Holds(o, s))) > 1
                && !note.Any(n => t[n].Page == t[l].Page && Notes.Over(t[n].Box, t[l].Box) && Notes.SizeWritten(t[n].Text, t[l].Box, names));
        }).ToHashSet();
        // Grubun tam çevresine çizilmiş boş kutu kesim çizgisidir, basılmaz.
        var cut = loose.Where(l => t[l].Empty && groups.Any(g => t[g].Page == t[l].Page && Shared(t[g].Box, t[l].Box) > 0.96 && Math.Abs(t[g].Box.Area - t[l].Box.Area) <= t[l].Box.Area * 0.04)).ToHashSet();

        // Üst üste duran grupsuz nesneler tek iştir: zemin, üstündeki resim, yazı.
        var rest = loose.Where(l => !frames.Contains(l) && !cut.Contains(l)).ToList();
        var builds = new List<Build>();
        foreach (int l in rest)
        {
            var touching = builds.Where(b => b.All.Any(o => t[o].Page == t[l].Page && Shared(t[o].Box, t[l].Box) >= 0.05)).ToList();
            var into = new Build { All = touching.SelectMany(b => b.All).Append(l).OrderByDescending(i => t[i].Box.Area).ToList() };
            builds.RemoveAll(touching.Contains);
            builds.Add(into);
        }
        // Gruplar: grupsuz bir zeminin üstündeyse onunla, üstünde grupsuz nesne varsa o nesneyle birlikte basılır.
        foreach (int g in groups)
        {
            // Notu olmayan resmin üstündeki grup, montaj fotoğrafına oturtulmuş tasarımdır; fotoğraf işe katılmaz.
            var under = builds.FirstOrDefault(b => !b.Grouped && t[b.All[0]].Page == t[g].Page && b.All.Any(l => Holds(l, g) && t[l].Box.Area > t[g].Box.Area * 1.04 && (!t[l].Photo || (HasNoteAbove(l) && !HasNoteAbove(g)))));
            if (under != null) under.All.Add(g);
            else builds.Add(new Build { All = { g }, Grouped = true });
        }
        foreach (var b in builds.Where(b => !b.Grouped && b.All.All(i => t[i].Kind != Kind.Group)).ToList())
        {
            var box = Union(b.All.Select(i => t[i].Box));
            var on = builds.Where(o => o.Grouped && t[o.All[0]].Page == t[b.All[0]].Page && (t[o.All[0]].Box.Holds(box) || (Shared(t[o.All[0]].Box, box) >= 0.05 && !b.All.Any(i => t[i].Photo) && !HasNoteAbove(b.All[0]))))
                .OrderByDescending(o => Shared(t[o.All[0]].Box, box)).ThenBy(o => t[o.All[0]].Box.Area).FirstOrDefault();
            if (on == null) continue;
            on.All.AddRange(b.All); builds.Remove(b);
        }
        foreach (var b in builds) b.Box = Union(b.All.Select(i => t[i].Box));

        // Yazılar: işin üstünde duran, işin parçasıdır; baskı notu ise parçası değildir.
        var notes = new List<int>();
        var letters = new List<Build>();
        foreach (int i in texts)
        {
            var on = builds.Where(b => t[b.All[0]].Page == t[i].Page && Shared(b.Box, t[i].Box) >= 0.5 && t[i].Box.Area < b.Box.Area * 1.5).OrderBy(b => b.Box.Area).FirstOrDefault();
            if (note.Contains(i) || on == null) notes.Add(i);
            else { on.All.Add(i); on.Box = Union(new[] { on.Box, t[i].Box }); }
        }
        // Hiçbir işin üstüne yazılmamış, not da olmayan büyük yazı baskının kendisi olabilir (araç yanı yazısı gibi).
        foreach (int i in notes.Where(i => !note.Contains(i) && Short(t[i].Box) >= 3 && !builds.Any(b => t[b.All[0]].Page == t[i].Page && Notes.Over(t[i].Box, b.Box))).ToList())
            letters.Add(new Build { All = { i }, Lettering = true, Box = t[i].Box });

        foreach (var b in builds.Where(b => !b.Grouped))
        {
            var shapes = b.All.Where(i => t[i].Kind != Kind.Text).ToList();
            if (!t[shapes[0]].Empty) continue;
            bool sized = note.Any(n => t[n].Page == t[shapes[0]].Page && Notes.Over(t[n].Box, b.Box) && Notes.SizeWritten(t[n].Text, b.Box, names));
            if (!sized) b.Doubt = shapes.Count == 1 && b.All.Count == 1 ? "Bu şeklin içinde renk yok, yalnızca çizgi." : "Çevresindeki boş çerçeve de işin parçası sayıldı.";
        }

        // Hangilerinin baskı yazısı var? Yazısı olmayan grupsuz nesne basılmaz ama gösterilir; çok küçükse yalnızca sayılır.
        var candidates = builds.Concat(letters).Where(b => b.Grouped || Short(b.Box) >= 1).ToList();
        var kept = notes.Where(i => !letters.Any(l => l.All[0] == i)).ToList();
        var read = Notes.Read(candidates.Select(b => (t[b.All[0]].Page, b.Box)).ToList(), kept.Select(i => new DrawnNote(t[i].Page, t[i].Box, t[i].Text)).ToList(), names, candidates.Select(b => b.All.All(i => t[i].Photo)).ToList()).Readings;
        var list = new List<Piece>();
        var show = new List<Piece>();
        for (int c = 0; c < candidates.Count; c++)
        {
            var b = candidates[c];
            var piece = new Piece(b.All[0], b.All.Skip(1).ToList(), b.Box, b.All.All(i => t[i].Photo), false, b.Doubt);
            bool known = read[c].Text.Length > 0;
            if (b.Lettering)
            {
                // Başlıktan belirgin büyük yazı sorulur; küçüğü açıklama olabilir, yalnızca gösterilir.
                double head = kept.Where(i => note.Contains(i) && t[i].Page == t[b.All[0]].Page).Select(i => t[i].Box.H).DefaultIfEmpty(0).Min();
                if (known && b.Box.H >= 1.5 * head) list.Add(piece with { Doubt = "Bu, gruplanmamış bir yazı." });
                else if (known || b.Box.H >= 10) show.Add(piece with { Leftover = true });
            }
            else if (b.Grouped || (known && (!read[c].Guess || (Short(b.Box) >= 3 && !(b.All.Count == 1 && t[b.All[0]].Empty))))) list.Add(piece);
            else if (Short(b.Box) >= 3 && !(b.All.Count == 1 && t[b.All[0]].Empty)) show.Add(piece with { Leftover = true });
        }
        show.AddRange(frames.Where(f => !t[f].Empty && Short(t[f].Box) >= 10).Select(f => new Piece(f, new(), t[f].Box, t[f].Photo, true, null)));
        list.AddRange(show.OrderByDescending(p => p.Box.Area).Take(MostLeftovers));
        var used = list.SelectMany(p => p.Parts.Append(p.Main)).ToHashSet();
        return new Result(list, notes.Where(i => !used.Contains(i)).ToList(), solid.Count(i => !used.Contains(i)));
    }
}
