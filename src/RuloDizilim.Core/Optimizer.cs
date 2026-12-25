using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace RuloDizilim
{
    /// <summary>İşleri malzemeye göre ayırır, her malzeme için rulo enlerini karşılaştırır.</summary>
    public static class Optimizer
    {
        public static NestingResult Run(IReadOnlyList<Job> jobs, IReadOnlyList<MaterialRule> materials, OptimizerOptions? options = null)
        {
            var opt = options ?? new OptimizerOptions();
            var result = new NestingResult();
            CheckInput(jobs, materials, result);
            if (!result.Ok) return result;

            foreach (var material in materials)
            {
                var own = jobs.Where(j => j.MaterialId == material.Id).ToList();
                if (own.Count == 0) continue;
                var r = Solve(own, material, opt, result.Errors);
                if (r != null) result.Materials.Add(r);
            }
            if (result.Ok) result.Errors.AddRange(LayoutValidator.Check(jobs, materials, result));
            return result;
        }

        private static void CheckInput(IReadOnlyList<Job> jobs, IReadOnlyList<MaterialRule> materials, NestingResult res)
        {
            foreach (var g in materials.GroupBy(m => m.Id).Where(g => g.Count() > 1))
                res.Errors.Add($"\"{g.Key}\" malzemesi birden fazla kez tanımlanmış.");
            foreach (var m in materials)
            {
                if (m.Rolls.Count == 0) res.Errors.Add($"{m.Name}: rulo eni girilmemiş.");
                foreach (var r in m.Rolls)
                    if (!(r.WidthCm - r.EdgeLeftCm - r.EdgeRightCm > 0) || r.EdgeLeftCm < 0 || r.EdgeRightCm < 0 || r.LeadStartCm < 0 || r.LeadEndCm < 0)
                        res.Errors.Add($"{m.Name}: {Cm(r.WidthCm)} cm rulo için kenar payları geçersiz.");
                if (m.GapCm < 0 || m.BleedCm < 0 || m.FinishCm < 0 || m.OverlapCm < 0 || m.MinRemainderCm < 0)
                    res.Errors.Add($"{m.Name}: paylar eksi olamaz.");
            }
            foreach (var g in jobs.GroupBy(j => j.Id).Where(g => g.Count() > 1))
                res.Errors.Add($"\"{g.Key}\" kimliği birden fazla işte kullanılmış.");
            foreach (var j in jobs)
            {
                string n = j.Name.Length > 0 ? j.Name : j.Id;
                if (j.MaterialId.Length == 0) res.Errors.Add($"{n}: malzeme atanmamış.");
                else if (materials.All(m => m.Id != j.MaterialId)) res.Errors.Add($"{n}: \"{j.MaterialId}\" malzemesi tanımlı değil.");
                bool sized = Valid(j.WidthCm) && Valid(j.HeightCm);
                if (!sized) res.Errors.Add($"{n}: ölçü geçersiz ({Cm(j.WidthCm)}×{Cm(j.HeightCm)} cm).");
                if (j.Quantity < 1) res.Errors.Add($"{n}: adet en az 1 olmalı.");
                if ((j.OverlapCm ?? 0) < 0 || (j.BleedCm ?? 0) < 0 || (j.FinishCm ?? 0) < 0) res.Errors.Add($"{n}: paylar eksi olamaz.");
                if (!sized) continue;
                foreach (double d in new[] { j.WidthCm, j.HeightCm })
                {
                    double round = Math.Round(d / 5) * 5, off = Math.Abs(d - round);
                    if (off > 0.02 && off <= 0.5) res.Warnings.Add($"{n}: {Cm(d)} cm ölçüsü {Cm(round)} cm mi olmalıydı?");
                }
                if (Math.Min(j.WidthCm, j.HeightCm) < 1) res.Warnings.Add($"{n}: çok küçük ({Cm(j.WidthCm)}×{Cm(j.HeightCm)} cm). Dosya 1:1 mi?");
            }
        }

        private static readonly System.Globalization.CultureInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        private static string Cm(double cm) => cm.ToString("0.##", Tr);

        private static bool Valid(double cm) => cm > 0 && cm <= 100000 && Units.FromCm(cm) > 0;

        // ---- Malzeme ------------------------------------------------------------------------

        private static MaterialResult? Solve(List<Job> jobs, MaterialRule m, OptimizerOptions opt, List<string> errors)
        {
            var specs = jobs.Select(j => JobSpec.From(j, m)).ToList();
            var rolls = m.Rolls.ToList();
            var can = new bool[specs.Count, rolls.Count];
            for (int j = 0; j < specs.Count; j++)
            {
                for (int r = 0; r < rolls.Count; r++) can[j, r] = Printable(specs[j], m, rolls[r]);
                if (!Enumerable.Range(0, rolls.Count).Any(r => can[j, r]))
                    errors.Add($"{specs[j].Job.Name}: {m.Name} için tanımlı hiçbir ruloya bu ayarlarla yerleşmiyor.");
            }
            if (errors.Count > 0) return null;

            bool priced = rolls.All(r => r.PricePerM2 != null);
            var all = new List<Candidate>();
            // İki tur: önce yalnızca maliyet; sonra her iş en az ekle basılabildiği en ve yöne kısıtlanarak.
            foreach (bool fewest in new[] { false, true })
            {
                bool[,] allowed = can;
                if (fewest)
                {
                    allowed = FewestSeams(specs, m, rolls, can, out bool changes);
                    if (!changes) break;
                }
                var singles = new Candidate?[rolls.Count];
                Parallel.For(0, rolls.Count, r =>
                {
                    // Tek en, iş başka ende daha az ekle basılabilse de denenir: elde yalnızca o rulo olabilir.
                    if (Enumerable.Range(0, specs.Count).All(j => can[j, r]))
                        singles[r] = ToCandidate(new[] { Pack(specs, m, rolls[r], opt, opt.Iterations, fewest) }, priced);
                });
                all.AddRange(singles.Where(c => c != null).Select(c => c!));
                if (rolls.Count > 1 && specs.Count > 1)
                {
                    var mixed = Mix(specs, m, rolls, allowed, singles.Select((c, r) => Enumerable.Range(0, specs.Count).All(j => allowed[j, r]) ? c : null).ToArray(), opt, priced, fewest);
                    if (mixed != null) all.Add(mixed);
                }
            }

            var res = new MaterialResult { Material = m };
            var ranked = RemoveDominated(all);
            if (ranked.Count == 0)
            {
                errors.Add($"{m.Name}: işlerin tamamını karşılayan bir dizilim bulunamadı.");
                return null;
            }
            var pick = Pick(ranked, m, opt, out var cheapest);
            double extra = 100 * (pick.Rank / cheapest.Rank - 1);
            if (extra > 0.05)
                res.Notes.Add($"Ek yeri sayılmasaydı {string.Join(" + ", cheapest.Rolls.Select(r => Cm(r.Roll.WidthCm)))} cm ({cheapest.SeamCount} ek yeri) önerilirdi. "
                    + $"Önerilen seçenek ondan %{extra.ToString("0.0", Tr)} {(priced ? "pahalı" : "fazla malzeme harcıyor")}, ama {cheapest.SeamCount - pick.SeamCount} ek yeri daha az.");
            res.Suggested = pick;
            res.ByWidth = ranked.Where(c => !c.Mixed).GroupBy(c => c.Rolls[0].Roll.WidthCm)
                .ToDictionary(g => g.Key, g => g.Contains(pick) ? pick : Pick(g.ToList(), m, opt, out _));
            ranked.Remove(pick);
            ranked.Insert(0, pick);
            res.Candidates = ranked;
            if (!priced && rolls.Any(r => r.PricePerM2 != null))
                res.Notes.Add("Bazı rulo enlerinin fiyatı girilmediği için karşılaştırma maliyete değil m²'ye göre yapıldı.");
            if (!res.Recommended.StockSufficient) res.Notes.Add("Önerilen dizilim için girilen rulo boyu yetmiyor.");
            if (res.Recommended.Rolls.Any(l => l.Sheets.Any(s => s.ExceedsTarget)))
                res.Notes.Add($"{opt.MaxSheetLengthCm:0} cm'den uzun tek parça var; bölünmedi, o baskı dosyası parça boyunda.");
            return res;
        }

        /// <summary>En ucuz seçenek; malzeme farkı sınırın altındaysa daha az ekli olan onun önüne geçer.</summary>
        private static Candidate Pick(List<Candidate> ranked, MaterialRule m, OptimizerOptions opt, out Candidate cheapest)
        {
            var first = cheapest = Cheapest(ranked, opt);
            double limit = first.Rank * (1 + m.FewerSeamsMaxExtraPercent / 100);
            var close = ranked.Where(c => c.StockSufficient == first.StockSufficient && c.SeamCount < first.SeamCount && c.Rank < limit).ToList();
            if (close.Count == 0) return first;
            int least = close.Min(c => c.SeamCount);
            return Cheapest(close.Where(c => c.SeamCount == least).ToList(), opt);
        }

        /// <summary>Stoğu yeten en ucuz seçenek. Birden çok en, ancak yeterince kazandırıyorsa tek enin önüne geçer.</summary>
        private static Candidate Cheapest(List<Candidate> list, OptimizerOptions opt)
        {
            var single = list.FirstOrDefault(c => !c.Mixed);
            var mixed = list.FirstOrDefault(c => c.Mixed);
            if (single == null || mixed == null) return single ?? mixed!;
            if (mixed.StockSufficient != single.StockSufficient) return mixed.StockSufficient ? mixed : single;
            return mixed.Rank < single.Rank * (1 - opt.MixedRollMinSavingPercent / 100) ? mixed : single;
        }

        /// <summary>Sıralar; aynı rulo enlerinde hem daha pahalı hem daha çok ekli olan seçenekleri eler.</summary>
        private static List<Candidate> RemoveDominated(List<Candidate> list)
        {
            var kept = new List<Candidate>();
            string Widths(Candidate c) => string.Join("+", c.Rolls.Select(r => r.Roll.WidthCm));
            foreach (var c in list.OrderByDescending(c => c.StockSufficient).ThenBy(c => c.Rank).ThenBy(c => c.SeamCount).ThenBy(c => c.Rolls[0].Roll.WidthCm))
                if (!kept.Any(k => Widths(k) == Widths(c) && k.SeamCount <= c.SeamCount)) kept.Add(c);
            return kept;
        }

        private static int Seams(JobSpec s, MaterialRule m, RollSpec r)
        {
            int u = Usable(r), max = MaxLength(m);
            if (Tiler.FitsWhole(s, u, max, false) || Tiler.FitsWhole(s, u, max, true)) return 0;
            return Tiler.Options(s, u, max).Min(o => o.Count) - 1;
        }

        /// <summary>Her işi yalnızca en az ekle basılabildiği enlere bırakır.</summary>
        private static bool[,] FewestSeams(List<JobSpec> specs, MaterialRule m, List<RollSpec> rolls, bool[,] can, out bool changes)
        {
            var allowed = (bool[,])can.Clone();
            changes = false;
            for (int j = 0; j < specs.Count; j++)
            {
                var ok = Enumerable.Range(0, rolls.Count).Where(r => can[j, r]).ToList();
                int least = ok.Min(r => Seams(specs[j], m, rolls[r]));
                foreach (int r in ok)
                {
                    int seams = Seams(specs[j], m, rolls[r]);
                    if (seams > least) { allowed[j, r] = false; changes = true; }
                    else if (seams > 0 && Tiler.Options(specs[j], Usable(rolls[r]), MaxLength(m)).Any(o => o.Count - 1 > seams)) changes = true;
                }
            }
            return allowed;
        }

        /// <summary>
        /// İşleri iki veya daha fazla ene paylaştırmayı dener. İşin bütün kopya ve parçaları tek ende kalır.
        /// </summary>
        private static Candidate? Mix(List<JobSpec> specs, MaterialRule m, List<RollSpec> rolls, bool[,] can,
            Candidate?[] singles, OptimizerOptions opt, bool priced, bool fewest)
        {
            int quick = Math.Max(20, opt.Iterations / 25);
            var cache = new Dictionary<string, RollLayout>();
            double Price(int roll, IReadOnlyList<int> members)
            {
                string key = roll + ":" + string.Join(",", members);
                if (!cache.TryGetValue(key, out var l))
                    cache[key] = l = Pack(members.Select(j => specs[j]).ToList(), m, rolls[roll], opt, quick, fewest);
                // Stokta yetmeyen boy, ancak başka çare yoksa seçilsin.
                return l.Areas.TotalM2 * (priced ? rolls[roll].PricePerM2!.Value : 1) + (l.StockSufficient ? 0 : 1e6);
            }
            double Value(int[] assign) => assign.Select((r, j) => (r, j)).GroupBy(x => x.r)
                .Sum(g => Price(g.Key, g.Select(x => x.j).ToList()));

            int best = -1;
            for (int r = 0; r < singles.Length; r++)
                if (singles[r] != null && (best < 0 || singles[r]!.Rank < singles[best]!.Rank)) best = r;

            // Başlangıç noktaları: her iş tek başına en ucuz eninde; ayrıca en iyi tek en.
            var starts = new List<int[]>
            {
                Enumerable.Range(0, specs.Count).Select(j => Enumerable.Range(0, rolls.Count).Where(r => can[j, r])
                    .OrderBy(r => Price(r, new[] { j })).First()).ToArray()
            };
            if (best >= 0) starts.Add(Enumerable.Repeat(best, specs.Count).ToArray());

            int[]? top = null; double topValue = double.MaxValue;
            foreach (var start in starts)
            {
                var a = start; double v = Value(a);
                for (bool improved = true; improved;)
                {
                    improved = false;
                    for (int j = 0; j < a.Length; j++)
                        for (int r = 0; r < rolls.Count; r++)
                        {
                            if (r == a[j] || !can[j, r]) continue;
                            var b = (int[])a.Clone(); b[j] = r;
                            double bv = Value(b);
                            if (bv < v - 1e-9) { a = b; v = bv; improved = true; }
                        }
                }
                if (v < topValue) { topValue = v; top = a; }
            }
            var used = top!.Distinct().OrderBy(r => r).ToList();
            if (used.Count < 2) return null;
            var layouts = new RollLayout[used.Count];
            Parallel.For(0, used.Count, i =>
                layouts[i] = Pack(specs.Where((_, j) => top![j] == used[i]).ToList(), m, rolls[used[i]], opt, opt.Iterations, fewest));
            return ToCandidate(layouts, priced);
        }

        private static Candidate ToCandidate(IReadOnlyList<RollLayout> layouts, bool priced)
        {
            var c = new Candidate
            {
                Rolls = layouts.ToList(),
                TotalM2 = layouts.Sum(l => l.Areas.TotalM2),
                StockSufficient = layouts.All(l => l.StockSufficient),
                PanelCount = layouts.Sum(l => l.Placements.Count(p => p.Piece.PanelCount > 1)),
                SeamCount = layouts.Sum(l => l.Placements.Count(p => p.Piece.PanelNo > 1))
            };
            c.WastePercent = 100 * (1 - layouts.Sum(l => l.Areas.NetM2) / c.TotalM2);
            if (priced) c.Cost = layouts.Sum(l => l.Areas.TotalM2 * l.Roll.PricePerM2!.Value);
            return c;
        }

        // ---- Tek rulo eni -------------------------------------------------------------------

        private static int Usable(RollSpec r) =>
            Units.FromCm(r.WidthCm) - Units.FromCm(r.EdgeLeftCm) - Units.FromCm(r.EdgeRightCm);

        private static int MaxLength(MaterialRule m) =>
            m.MaxPieceLengthCm == null ? int.MaxValue / 4 : Units.FromCm(m.MaxPieceLengthCm.Value);

        private static bool Printable(JobSpec s, MaterialRule m, RollSpec r)
        {
            int u = Usable(r), max = MaxLength(m);
            return Tiler.FitsWhole(s, u, max, false) || Tiler.FitsWhole(s, u, max, true) || Tiler.Options(s, u, max).Count > 0;
        }

        private static RollLayout Pack(List<JobSpec> specs, MaterialRule m, RollSpec roll, OptimizerOptions opt, int iterations, bool fewestSeams)
        {
            int u = Usable(roll), max = MaxLength(m), gap = Units.FromCm(m.GapCm);
            var types = new List<WholeType>();
            var tiled = new List<TiledCopy>();
            int group = 0;
            foreach (var s in specs)
            {
                bool f0 = Tiler.FitsWhole(s, u, max, false), f90 = Tiler.FitsWhole(s, u, max, true);
                if (f0 || f90) { types.Add(new WholeType { Spec = s, Fits0 = f0, Fits90 = f90, Count = s.Job.Quantity }); continue; }
                var options = Tiler.Options(s, u, max);
                if (fewestSeams) options = options.Where(o => o.Count == options.Min(x => x.Count)).ToList();
                for (int c = 1; c <= s.Job.Quantity; c++)
                    tiled.Add(new TiledCopy { Spec = s, Copy = c, OptionGroup = group, Options = options });
                group++;
            }
            var layout = new Packer(u, gap, types.ToArray(), tiled.ToArray()).Search(iterations, opt.Seed);
            return Finish(layout, types, m, roll, opt, u, gap);
        }

        private static RollLayout Finish(Packer.Layout l, List<WholeType> types, MaterialRule m, RollSpec roll, OptimizerOptions opt, int u, int gap)
        {
            var res = new RollLayout { Roll = roll, PackedLength = l.Length };
            var copies = new int[types.Count];
            int minOff = Units.FromCm(opt.MinOffcutCm), target = Units.FromCm(opt.MaxSheetLengthCm);
            long gapArea = (long)Math.Max(0, l.Bands.Count - 1) * gap * u;
            int y = 0; Sheet? sheet = null;
            foreach (var band in l.Bands)
            {
                foreach (var it in band.Items)
                {
                    Piece piece = it.Piece ?? new Piece
                    {
                        Job = types[it.Type].Spec.Job, Copy = ++copies[it.Type], PanelNo = 1, PanelCount = 1,
                        CropW = types[it.Type].Spec.W, CropH = types[it.Type].Spec.H
                    };
                    res.Placements.Add(new Placement { Piece = piece, X = it.X, Y = y + it.Y, Rotated = it.Rot });
                }
                foreach (var f in band.Free)
                    if (f.W >= minOff && f.H >= minOff) res.Offcuts.Add(new Rect(f.X, y + f.Y, f.W, f.H));
                gapArea += band.GapArea;

                if (sheet == null || y + band.Height - sheet.StartY > target)
                    res.Sheets.Add(sheet = new Sheet { StartY = y });
                sheet.Length = y + band.Height - sheet.StartY;
                sheet.ExceedsTarget = sheet.Length > target;
                y += band.Height + gap;
            }

            long full = Units.FromCm(roll.WidthCm);
            long length = l.Length + (long)Units.FromCm(roll.LeadStartCm) + Units.FromCm(roll.LeadEndCm);
            res.LengthCm = Units.ToCm(length);
            long total = full * length, net = 0, extended = 0, printed = 0;
            foreach (var p in res.Placements)
            {
                printed += (long)p.W * p.H;
                if (p.Piece.PanelNo != 1) continue;
                var s = JobSpec.From(p.Piece.Job, m);
                extended += (long)s.W * s.H;
                net += (long)(s.W - 2 * s.Margin) * (s.H - 2 * s.Margin);
            }
            long margin = total - (long)u * l.Length;
            res.Areas = new AreaBreakdown
            {
                TotalM2 = Units.ToM2(total), NetM2 = Units.ToM2(net),
                BleedAndFinishM2 = Units.ToM2(extended - net), OverlapM2 = Units.ToM2(printed - extended),
                CutGapM2 = Units.ToM2(gapArea), MachineMarginM2 = Units.ToM2(margin),
                PlacementLossM2 = Units.ToM2(total - margin - gapArea - printed)
            };
            return res;
        }
    }
}
