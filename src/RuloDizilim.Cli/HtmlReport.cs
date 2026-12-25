using System.Globalization;
using System.Net;
using System.Text;

namespace RuloDizilim.Cli;

/// <summary>Operatör için yazdırılabilir rapor: seçenekler, dizilim çizimi, montaj şeması.</summary>
public static class HtmlReport
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] Fills = { "#cfe3f7", "#fbe0c3", "#d3ecd2", "#ecd6ee", "#f8efb8", "#cdebe9", "#f6d3d3", "#dcdcf5" };

    public static string Write(NestingResult result, DateTime date, IReadOnlyList<(string Job, string Note, string After)>? notes = null, IReadOnlyList<(string Letter, string Name)>? files = null)
    {
        var b = new StringBuilder();
        b.Append("<!DOCTYPE html><html lang=\"tr\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Dizilim raporu</title><style>")
         .Append("body{font:15px/1.5 system-ui,'Segoe UI',sans-serif;color:#1d2329;background:#fff;max-width:1100px;margin:24px auto;padding:0 20px}")
         .Append("h1{font-size:24px;margin:0}h2{font-size:20px;margin:36px 0 8px;border-top:2px solid #1d2329;padding-top:12px}h3{font-size:16px;margin:20px 0 6px}")
         .Append("table{border-collapse:collapse;margin:8px 0;font-variant-numeric:tabular-nums}td,th{padding:4px 14px 4px 0;text-align:right;border-bottom:1px solid #d5dade}")
         .Append("th{font-weight:600}td:first-child,th:first-child{text-align:left}tr.on td{font-weight:700}.warn{background:#fff3cd;padding:8px 12px;margin:8px 0}")
         .Append("svg{display:block;width:100%;height:auto;margin:4px 0 14px}.m svg{max-width:460px}.s{color:#55606a}@media print{h2{break-before:page}h2:first-of-type{break-before:auto}figure,svg{break-inside:avoid}}</style>");
        b.Append($"<h1>Dizilim raporu</h1><p class=\"s\">{date.ToString("d MMMM yyyy HH:mm", Tr)}</p>");
        foreach (var w in result.Warnings) b.Append($"<p class=\"warn\">{E(w)}</p>");
        // Birkaç firmanın işi aynı ruloda: kesilen parçalar bu listeyle ayrılır.
        if (files != null)
            b.Append("<h3>Hangi harf kimin?</h3><table>").Append(string.Concat(files.Select((f, i) => $"<tr><td style=\"background:{Fills[i % Fills.Length]};text-align:center;padding:4px 12px;font-weight:700\">{E(f.Letter)}</td><td style=\"text-align:left;padding-left:12px\">{E(f.Name)}</td></tr>"))).Append("</table>");
        foreach (var m in result.Materials) Material(b, m, files?.Select(f => f.Letter + " · ").ToList());
        if (notes?.Count > 0)
        {
            b.Append("<h2>Dosyadaki notlar</h2><table><tr><th>İş</th><th style=\"text-align:left\">Not</th><th style=\"text-align:left\">Baskıdan sonra</th></tr>");
            foreach (var (job, note, after) in notes) b.Append($"<tr><td>{E(job)}</td><td style=\"text-align:left\">{E(note)}</td><td style=\"text-align:left;font-weight:700\">{E(after)}</td></tr>");
            b.Append("</table>");
        }
        return b.Append("</html>").ToString();
    }

    private static void Material(StringBuilder b, MaterialResult m, List<string>? owners)
    {
        var c = m.Recommended;
        b.Append($"<h2>{E(m.Material.Name)}</h2>");
        foreach (var n in m.Notes) b.Append($"<p class=\"warn\">{E(n)}</p>");

        bool cost = m.Candidates.Any(x => x.Cost != null);
        b.Append("<table><tr><th>Rulo</th><th>Boy</th><th>Malzeme</th><th>Fire</th><th>Bölünen parça</th><th>Ek yeri</th>").Append(cost ? "<th>Tutar</th>" : "").Append("</tr>");
        foreach (var x in m.Candidates)
        {
            string rolls = string.Join(" + ", x.Rolls.Select(r => N(r.Roll.WidthCm, 1) + " cm")) + (x == c && x != m.Suggested ? " (seçilen)" : x == m.Suggested ? " (önerilen)" : "") + (x.StockSufficient ? "" : " (stok yetmiyor)");
            string lengths = string.Join(" + ", x.Rolls.Select(r => N(r.LengthCm / 100, 2) + " m"));
            b.Append($"<tr{(x == c ? " class=\"on\"" : "")}><td>{rolls}</td><td>{lengths}</td><td>{N(x.TotalM2, 2)} m²</td><td>%{x.WastePercent.ToString("0.0", Tr)}</td><td>{x.PanelCount}</td><td>{x.SeamCount}</td>")
             .Append(cost ? $"<td>{(x.Cost is double t ? N(t, 2) : "–")}</td>" : "").Append("</tr>");
        }
        b.Append("</table>");

        foreach (var l in c.Rolls)
        {
            var a = l.Areas;
            b.Append($"<h3>{N(l.Roll.WidthCm, 1)} cm rulo, {N(l.LengthCm / 100, 2)} m</h3>");
            b.Append("<table><tr><th>Net iş</th><th>Taşma ve bitiş</th><th>Bindirme</th><th>Kesim boşluğu</th><th>Makine payı</th><th>Yerleşim kaybı</th></tr><tr>")
             .Append(string.Concat(new[] { a.NetM2, a.BleedAndFinishM2, a.OverlapM2, a.CutGapM2, a.MachineMarginM2, a.PlacementLossM2 }.Select(v => $"<td>{N(v, 2)} m²</td>")))
             .Append("</tr></table>");
            var jobs = l.Placements.Select(p => p.Piece.Job).Distinct().ToList();
            for (int i = 0; i < l.Sheets.Count; i++) SheetSvg(b, l, l.Sheets[i], i + 1, j => owners == null ? jobs.IndexOf(j) : Math.Max(0, owners.FindIndex(o => j.Name.StartsWith(o, StringComparison.Ordinal))));
            if (l.Offcuts.Count > 0)
                b.Append("<p class=\"s\">Kullanılabilir artık: ").Append(string.Join(", ", l.Offcuts.OrderByDescending(o => o.Area).Take(6).Select(o => $"{Cm(o.W)}×{Cm(o.H)} cm"))).Append("</p>");
        }

        var tiled = c.Rolls.SelectMany(l => l.Placements).Where(p => p.Piece.PanelCount > 1 && p.Piece.Copy == 1).GroupBy(p => p.Piece.Job).ToList();
        if (tiled.Count > 0) b.Append("<h3>Montaj şeması</h3><p class=\"s\">1 numaradan başlayın. Sağdaki ve üstteki parça üste gelir; kesikli çizgi, üstteki parçanın hizalanacağı yerdir.</p>");
        foreach (var g in tiled) Montage(b, m.Material, g.Key, g.Select(p => p.Piece).OrderBy(p => p.PanelNo).ToList());
    }

    /// <summary>Rulo soldan sağa akar: yatay eksen rulo boyu, dikey eksen rulo eni (sol kenar üstte; ayna görüntüsü değildir).</summary>
    private static void SheetSvg(StringBuilder b, RollLayout l, Sheet s, int no, Func<Job, int> color)
    {
        double w = l.Roll.WidthCm, len = Units.ToCm(s.Length), view = Math.Max(len, 500); // tüm sayfalar aynı ölçekte çizilir
        b.Append($"<p class=\"s\">Sayfa {no}: {N(len / 100, 2)} m</p><svg viewBox=\"-1 -1 {V(view + 2)} {V(w + 2)}\" role=\"img\" aria-label=\"Sayfa {no} dizilimi\">");
        b.Append($"<rect width=\"{V(len)}\" height=\"{V(w)}\" fill=\"#eceff1\" stroke=\"#7b8790\" stroke-width=\".4\"/>");
        foreach (var p in l.Placements.Where(p => p.Y >= s.StartY && p.Y < s.StartY + s.Length))
        {
            double x = Units.ToCm(p.Y - s.StartY), y = l.Roll.EdgeLeftCm + Units.ToCm(p.X), pw = Units.ToCm(p.H), ph = Units.ToCm(p.W);
            b.Append($"<rect x=\"{V(x)}\" y=\"{V(y)}\" width=\"{V(pw)}\" height=\"{V(ph)}\" fill=\"{Fills[color(p.Piece.Job) % Fills.Length]}\" stroke=\"#1d2329\" stroke-width=\".4\"/>");
            Text(b, x, y, pw, ph, p.Piece.Label, $"{Cm(p.Piece.CropW)}×{Cm(p.Piece.CropH)}" + (p.Rotated ? " (90°)" : ""), view / 90);
        }
        b.Append("</svg>");
    }

    private static void Montage(StringBuilder b, MaterialRule m, Job j, List<Piece> parts)
    {
        double margin = (j.BleedCm ?? m.BleedCm) + (j.FinishCm ?? m.FinishCm);
        double w = j.WidthCm + 2 * margin, h = j.HeightCm + 2 * margin, f = Math.Max(w, h) / 32;
        string Seams(IEnumerable<int> starts) => string.Join(" ve ", starts.Where(x => x > 0).Distinct().OrderBy(x => x).Select(x => N(Units.ToCm(x) - margin, 1))) is { Length: > 0 } t ? t + " cm" : "";
        string v = Seams(parts.Select(p => p.CropX)), y = Seams(parts.Select(p => p.CropY));
        b.Append($"<div class=\"m\"><p><b>{E(j.Name)}</b>, {N(j.WidthCm, 1)}×{N(j.HeightCm, 1)} cm{(j.Quantity > 1 ? $", {j.Quantity} adet" : "")}, bindirme {N(j.OverlapCm ?? m.OverlapCm, 1)} cm.")
         .Append(v.Length > 0 ? $" Birleşim yeri soldan {v}." : "").Append(y.Length > 0 ? $" Birleşim yeri alttan {y}." : "").Append("</p>");
        b.Append($"<svg viewBox=\"-1 -1 {V(w + 2)} {V(h + 2)}\" role=\"img\" aria-label=\"Montaj şeması\"><rect width=\"{V(w)}\" height=\"{V(h)}\" fill=\"#f4f6f7\" stroke=\"#1d2329\" stroke-width=\"{V(f / 12)}\"/>");
        foreach (var p in parts)
        {
            double x = Units.ToCm(p.CropX), yb = Units.ToCm(p.CropY), pw = Units.ToCm(p.CropW), ph = Units.ToCm(p.CropH);
            if (p.CropX > 0) b.Append($"<line x1=\"{V(x)}\" x2=\"{V(x)}\" y1=\"{V(h - yb - ph)}\" y2=\"{V(h - yb)}\" stroke=\"#b3261e\" stroke-width=\"{V(f / 8)}\" stroke-dasharray=\"{V(f / 2)}\"/>");
            if (p.CropY > 0) b.Append($"<line x1=\"{V(x)}\" x2=\"{V(x + pw)}\" y1=\"{V(h - yb)}\" y2=\"{V(h - yb)}\" stroke=\"#b3261e\" stroke-width=\"{V(f / 8)}\" stroke-dasharray=\"{V(f / 2)}\"/>");
            Text(b, x, h - yb - ph, pw, ph, $"{p.PanelNo}/{p.PanelCount}", $"{N(pw, 1)}×{N(ph, 1)}", f);
        }
        b.Append("</svg></div>");
    }

    /// <summary>Kutuya sığan yazı; sığmıyorsa küçülür, okunmayacak kadar küçülüyorsa yazılmaz.</summary>
    private static void Text(StringBuilder b, double x, double y, double w, double h, string line1, string line2, double size)
    {
        bool turn = h > w * 1.6;
        double along = turn ? h : w, across = turn ? w : h;
        double s = Math.Min(size * 1.6, Math.Min(along * .92 / (Math.Max(line1.Length, line2.Length) * .58), across / 2.7));
        if (s < size * .45) return;
        double cx = x + w / 2, cy = y + h / 2;
        b.Append($"<g text-anchor=\"middle\" font-size=\"{V(s)}\" fill=\"#1d2329\"{(turn ? $" transform=\"rotate(-90 {V(cx)} {V(cy)})\"" : "")}>")
         .Append($"<text x=\"{V(cx)}\" y=\"{V(cy - s * .15)}\" font-weight=\"600\">{E(line1)}</text><text x=\"{V(cx)}\" y=\"{V(cy + s)}\">{E(line2)}</text></g>");
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
    private static string V(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
    private static string N(double d, int digits) => d.ToString(digits == 1 ? "0.#" : "0.00", Tr);
    private static string Cm(int u) => N(Units.ToCm(u), 1);
}
