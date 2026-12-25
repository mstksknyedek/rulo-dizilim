using System;
using System.Collections.Generic;
using System.Linq;

namespace RuloDizilim
{
    /// <summary>Bir eksendeki dilim: başlangıç ve basılan uzunluk (bindirme dahil).</summary>
    internal struct Slice
    {
        public int Start, Length;
        public Slice(int start, int length) { Start = start; Length = length; }
        public int End => Start + Length;
    }

    /// <summary>Bir işin belli bir rulo enindeki basılma biçimi.</summary>
    internal sealed class TileOption
    {
        public bool Rotated;
        public List<Slice> Columns = null!;
        public List<Slice> Rows = null!;
        public int Count => Columns.Count * Rows.Count;
    }

    /// <summary>Kuralların iş üzerindeki son hâli (iş ayarı, yoksa malzeme ayarı), iç birimle.</summary>
    internal sealed class JobSpec
    {
        public Job Job = null!;
        public int Margin, W, H, Overlap, MinRemainder;
        public bool Rotate;
        public SplitPolicy Policy;

        public static JobSpec From(Job j, MaterialRule m)
        {
            int margin = Units.FromCm(j.BleedCm ?? m.BleedCm) + Units.FromCm(j.FinishCm ?? m.FinishCm);
            return new JobSpec
            {
                Job = j,
                Margin = margin,
                W = Units.FromCm(j.WidthCm) + 2 * margin,
                H = Units.FromCm(j.HeightCm) + 2 * margin,
                Overlap = Units.FromCm(j.OverlapCm ?? m.OverlapCm),
                MinRemainder = Units.FromCm(m.MinRemainderCm),
                Rotate = j.AllowRotation ?? m.AllowRotation,
                Policy = j.SplitPolicy ?? m.SplitPolicy
            };
        }

        public bool HasManualSeams => (Job.VerticalSeamsCm?.Count ?? 0) + (Job.HorizontalSeamsCm?.Count ?? 0) > 0;
    }

    internal static class Tiler
    {
        /// <summary>
        /// Uzunluğu <paramref name="total"/> olan ekseni en fazla <paramref name="max"/> uzunluğunda parçalara böler.
        /// Komşu parçalar <paramref name="overlap"/> kadar ortak alan basar: her parçanın sonu bir sonrakinin başını geçer.
        /// Mümkün değilse null döner.
        /// </summary>
        public static List<Slice>? Split(int total, int max, int overlap, int minRemainder, SplitPolicy policy, bool remainderAtStart)
        {
            if (total <= max) return new List<Slice> { new Slice(0, total) };
            if (max <= overlap) return null;

            int n = (int)(((long)total - overlap + (max - overlap) - 1) / (max - overlap));
            long printed = total + (long)(n - 1) * overlap;
            var sizes = new int[n];

            if (policy == SplitPolicy.FullPlusRemainder)
            {
                for (int i = 0; i < n - 1; i++) sizes[i] = max;
                sizes[n - 1] = (int)(printed - (long)(n - 1) * max);
                int missing = minRemainder - sizes[n - 1];
                if (missing > 0)
                {
                    // Dar şeridi düzgün yapıştırmak zor: açığı bir önceki parçadan al.
                    if (max - missing >= minRemainder)
                    {
                        sizes[n - 1] += missing;
                        sizes[n - 2] -= missing;
                    }
                    else policy = SplitPolicy.Equal;
                }
                if (policy == SplitPolicy.FullPlusRemainder && remainderAtStart) Array.Reverse(sizes);
            }
            if (policy == SplitPolicy.Equal)
            {
                for (int i = 0; i < n; i++) sizes[i] = (int)(printed / n) + (i < printed % n ? 1 : 0);
            }
            if (sizes.Any(s => s <= overlap)) return null;

            var slices = new List<Slice>(n);
            int pos = 0;
            foreach (int s in sizes) { slices.Add(new Slice(pos, s)); pos += s - overlap; }
            return slices;
        }

        /// <summary>Elle verilen birleşim yerlerinden dilimler. Birleşim yeri, üste gelen parçanın başladığı yerdir.</summary>
        public static List<Slice>? FromSeams(int total, int margin, IEnumerable<double>? seamsCm, int overlap)
        {
            var cuts = new List<int> { 0 };
            if (seamsCm != null) cuts.AddRange(seamsCm.Select(s => Units.FromCm(s) + margin).OrderBy(s => s));
            var slices = new List<Slice>();
            for (int i = 0; i < cuts.Count; i++)
            {
                bool last = i == cuts.Count - 1;
                int end = last ? total : cuts[i + 1] + overlap;
                if (end > total || end - cuts[i] <= (last ? 0 : overlap)) return null;
                slices.Add(new Slice(cuts[i], end - cuts[i]));
            }
            return slices;
        }

        public static bool FitsWhole(JobSpec s, int usable, int maxLen, bool rotated) =>
            !s.HasManualSeams && (rotated
                ? s.Rotate && s.H <= usable && s.W <= maxLen
                : s.W <= usable && s.H <= maxLen);

        /// <summary>İş bütün sığmıyorsa bu rulodaki bölme seçenekleri; boş liste "bu ruloda basılamaz" demektir.</summary>
        public static List<TileOption> Options(JobSpec s, int usable, int maxLen)
        {
            var list = new List<TileOption>();
            if (!s.Job.AllowSplit && !s.HasManualSeams) return list;
            foreach (bool rot in new[] { false, true })
            {
                if (rot && !s.Rotate) continue;
                int maxW = rot ? maxLen : usable, maxH = rot ? usable : maxLen;
                List<Slice>? cols, rows;
                if (s.HasManualSeams)
                {
                    cols = FromSeams(s.W, s.Margin, s.Job.VerticalSeamsCm, s.Overlap);
                    rows = FromSeams(s.H, s.Margin, s.Job.HorizontalSeamsCm, s.Overlap);
                    if (cols == null || rows == null) continue;
                    if (cols.Any(c => c.Length > maxW) || rows.Any(r => r.Length > maxH)) continue;
                }
                else
                {
                    // Dönmemiş işte rulo eni tasarımı yan yana parçalara, dönmüş işte üst üste parçalara böler.
                    cols = Split(s.W, maxW, s.Overlap, s.MinRemainder, s.Policy, s.Job.RemainderAtStart);
                    rows = Split(s.H, maxH, s.Overlap, s.MinRemainder, s.Policy, s.Job.RemainderAtStart);
                    if (cols == null || rows == null) continue;
                    if (s.Job.SplitDirection == SplitDirection.SideBySide && cols.Count == 1) continue;
                    if (s.Job.SplitDirection == SplitDirection.Stacked && rows.Count == 1) continue;
                }
                list.Add(new TileOption { Rotated = rot, Columns = cols, Rows = rows });
            }
            return list;
        }

        public static List<Piece> Pieces(JobSpec s, TileOption o, int copy)
        {
            var list = new List<Piece>(o.Count);
            for (int r = 0; r < o.Rows.Count; r++)
                for (int c = 0; c < o.Columns.Count; c++)
                    list.Add(new Piece
                    {
                        Job = s.Job, Copy = copy, Column = c, Row = r,
                        PanelNo = r * o.Columns.Count + c + 1, PanelCount = o.Count,
                        CropX = o.Columns[c].Start, CropW = o.Columns[c].Length,
                        CropY = o.Rows[r].Start, CropH = o.Rows[r].Length
                    });
            return list;
        }
    }
}
