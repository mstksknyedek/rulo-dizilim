using System;
using System.Collections.Generic;
using System.Linq;

namespace RuloDizilim
{
    /// <summary>
    /// Bitmiş dizilimi, üreten koddan bağımsız olarak yeniden denetler.
    /// Yalnızca iş listesine ve son koordinatlara bakar; tek bir sorun bile çıktıyı durdurur.
    /// </summary>
    public static class LayoutValidator
    {
        public static List<string> Check(IReadOnlyList<Job> jobs, IReadOnlyList<MaterialRule> materials, NestingResult result)
        {
            var errors = new List<string>();
            foreach (var m in materials)
            {
                var own = jobs.Where(j => j.MaterialId == m.Id).ToList();
                if (own.Count == 0) continue;
                var r = result.Materials.Where(x => x.Material.Id == m.Id).ToList();
                if (r.Count != 1) { errors.Add($"{m.Name}: dizilim eksik."); continue; }
                foreach (var c in r[0].Candidates) errors.AddRange(CheckCandidate(own, m, c));
            }
            return errors;
        }

        public static List<string> CheckCandidate(IReadOnlyList<Job> jobs, MaterialRule m, Candidate c)
        {
            var e = new List<string>();
            var all = c.Rolls.SelectMany(l => l.Placements.Select(p => (Layout: l, P: p))).ToList();

            int expected = jobs.Sum(j => j.Quantity);
            int placed = all.Select(x => (x.P.Piece.Job.Id, x.P.Piece.Copy)).Distinct().Count();
            if (placed != expected) e.Add($"{m.Name}: {expected} iş girdi, {placed} iş yerleşti.");

            foreach (var j in jobs)
                for (int copy = 1; copy <= j.Quantity; copy++)
                    CheckCopy(j, copy, m, all.Where(x => x.P.Piece.Job == j && x.P.Piece.Copy == copy).ToList(), e);

            foreach (var l in c.Rolls) CheckRoll(l, m, e);
            return e;
        }

        /// <summary>Parçalar yan yana konduğunda iş eksiksiz tamamlanıyor mu, fazlalık doğru kenarda mı?</summary>
        private static void CheckCopy(Job j, int copy, MaterialRule m, List<(RollLayout Layout, Placement P)> parts, List<string> e)
        {
            string n = $"{m.Name} / {(j.Name.Length > 0 ? j.Name : j.Id)} #{copy}";
            if (parts.Count == 0) { e.Add($"{n}: yerleşmemiş."); return; }

            int margin = Units.FromCm(j.BleedCm ?? m.BleedCm) + Units.FromCm(j.FinishCm ?? m.FinishCm);
            int w = Units.FromCm(j.WidthCm) + 2 * margin, h = Units.FromCm(j.HeightCm) + 2 * margin;
            int overlap = Units.FromCm(j.OverlapCm ?? m.OverlapCm);

            int cols = parts.Max(x => x.P.Piece.Column) + 1, rows = parts.Max(x => x.P.Piece.Row) + 1;
            if (parts.Count != cols * rows || parts.Any(x => x.P.Piece.PanelCount != parts.Count)
                || parts.Select(x => x.P.Piece.PanelNo).Distinct().Count() != parts.Count)
            { e.Add($"{n}: parça sayısı tutmuyor."); return; }
            if (parts.Count > 1 && !j.AllowSplit && j.VerticalSeamsCm == null && j.HorizontalSeamsCm == null)
                e.Add($"{n}: bölünmemesi gerekirken bölünmüş.");

            foreach (var x in parts)
            {
                var p = x.P.Piece;
                if (p.PanelNo != p.Row * cols + p.Column + 1) e.Add($"{n}: parça numarası montaj sırasına uymuyor.");
                var right = parts.FirstOrDefault(y => y.P.Piece.Row == p.Row && y.P.Piece.Column == p.Column + 1).P?.Piece;
                var up = parts.FirstOrDefault(y => y.P.Piece.Column == p.Column && y.P.Piece.Row == p.Row + 1).P?.Piece;
                if (p.Column == 0 && p.CropX != 0 || p.Row == 0 && p.CropY != 0) e.Add($"{n}: sol/alt kenar eksik.");
                if (right == null ? p.CropX + p.CropW != w : p.CropX + p.CropW - right.CropX != overlap)
                    e.Add($"{n}: {p.PanelNo}. parçanın sağ kenarı hatalı.");
                if (up == null ? p.CropY + p.CropH != h : p.CropY + p.CropH - up.CropY != overlap)
                    e.Add($"{n}: {p.PanelNo}. parçanın üst kenarı hatalı.");
                if (right != null && (right.CropY != p.CropY || right.CropH != p.CropH)) e.Add($"{n}: sıra hizası bozuk.");
                if (up != null && (up.CropX != p.CropX || up.CropW != p.CropW)) e.Add($"{n}: sütun hizası bozuk.");
            }

            if (parts.Any(x => x.P.Rotated) && !(j.AllowRotation ?? m.AllowRotation)) e.Add($"{n}: döndürme yasakken dönmüş.");
            if (parts.Select(x => x.P.Rotated).Distinct().Count() > 1) e.Add($"{n}: parçalar farklı yönde.");
            if (parts.Select(x => x.Layout).Distinct().Count() > 1) { e.Add($"{n}: parçalar farklı rulolarda."); return; }

            var bands = Bands(parts[0].Layout.Placements);
            var idx = parts.Select(x => bands.FindIndex(b => x.P.Y >= b.From && x.P.Y + x.P.H <= b.To)).Distinct().OrderBy(i => i).ToList();
            if (idx[idx.Count - 1] - idx[0] != idx.Count - 1) e.Add($"{n}: parçalar art arda basılmıyor.");
        }

        private static void CheckRoll(RollLayout l, MaterialRule m, List<string> e)
        {
            string n = $"{m.Name} {l.Roll.WidthCm:0.#} cm";
            int gap = Units.FromCm(m.GapCm);
            int u = Units.FromCm(l.Roll.WidthCm) - Units.FromCm(l.Roll.EdgeLeftCm) - Units.FromCm(l.Roll.EdgeRightCm);
            foreach (var p in l.Placements)
                if (p.X < 0 || p.Y < 0 || p.X + p.W > u || p.Y + p.H > l.PackedLength)
                    e.Add($"{n}: {p.Piece.Label} baskı alanının dışına taşıyor.");

            var ps = l.Placements.OrderBy(p => p.Y).ToList();
            for (int i = 0; i < ps.Count; i++)
                for (int k = i + 1; k < ps.Count && ps[k].Y < ps[i].Y + ps[i].H + gap; k++)
                    if (ps[k].X < ps[i].X + ps[i].W + gap && ps[i].X < ps[k].X + ps[k].W + gap)
                        e.Add($"{n}: {ps[i].Piece.Label} ile {ps[k].Piece.Label} arasında kesim boşluğu yok.");

            if (ps.Count > 0 && ps.Max(p => p.Y + p.H) != l.PackedLength) e.Add($"{n}: hesaplanan boy yerleşimle tutmuyor.");
            foreach (var b in Bands(ps))
                if (!Cuttable(ps.Where(p => p.Y >= b.From && p.Y + p.H <= b.To).ToList(), gap))
                { e.Add($"{n}: {Units.ToCm(b.From):0.#}. cm'deki şerit boydan boya kesimle ayrılamıyor."); }
            foreach (var p in l.Placements)
                if (l.Sheets.Count(s => p.Y >= s.StartY && p.Y + p.H <= s.StartY + s.Length) != 1)
                    e.Add($"{n}: {p.Piece.Label} çıktı sayfalarına tam oturmuyor.");
        }

        /// <summary>Ruloyu boydan boya geçen enine kesimlerin ayırdığı şeritler.</summary>
        private static List<(int From, int To)> Bands(IEnumerable<Placement> placements)
        {
            var list = new List<(int From, int To)>();
            foreach (var p in placements.OrderBy(p => p.Y))
            {
                if (list.Count > 0 && p.Y < list[list.Count - 1].To)
                    list[list.Count - 1] = (list[list.Count - 1].From, Math.Max(list[list.Count - 1].To, p.Y + p.H));
                else list.Add((p.Y, p.Y + p.H));
            }
            return list;
        }

        /// <summary>Kalan parçalar, her seferinde bir kenardan karşı kenara giden kesimlerle tek tek ayrılabiliyor mu?</summary>
        private static bool Cuttable(List<Placement> s, int gap)
        {
            if (s.Count <= 1) return true;
            foreach (bool alongX in new[] { true, false })
            {
                var o = s.OrderBy(p => alongX ? p.X : p.Y).ToList();
                int end = 0;
                for (int i = 0; i < o.Count; i++)
                {
                    int from = alongX ? o[i].X : o[i].Y, to = from + (alongX ? o[i].W : o[i].H);
                    if (i > 0 && from >= end + gap)
                        return Cuttable(o.Take(i).ToList(), gap) && Cuttable(o.Skip(i).ToList(), gap);
                    end = Math.Max(end, to);
                }
            }
            return false;
        }
    }
}
