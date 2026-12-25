using System;
using System.Collections.Generic;
using System.Linq;

namespace RuloDizilim
{
    /// <summary>Bölünmeden basılan, aynı ölçüdeki kopyalar.</summary>
    internal sealed class WholeType
    {
        public JobSpec Spec = null!;
        public bool Fits0, Fits90;
        public int Count;
        public long Area => (long)Spec.W * Spec.H;
    }

    /// <summary>Bölünen işin tek kopyası; parçaları ruloda art arda basılır.</summary>
    internal sealed class TiledCopy
    {
        public JobSpec Spec = null!;
        public int Copy;
        public int OptionGroup;
        public List<TileOption> Options = null!;
    }

    /// <summary>
    /// Boydan boya kesime uygun dizilim. Rulo önce enine kesimlerle şeritlere ayrılır; her şerit,
    /// bir kenarından diğerine giden kesimlerle küçülür. Yerleşim bu kesimlerin kendisinden üretildiği
    /// için falçatanın bir işin ortasında durması gereken bir dizilim oluşamaz.
    /// </summary>
    internal sealed class Packer
    {
        internal struct Item { public int Type; public Piece? Piece; public int X, Y; public bool Rot; }

        internal sealed class Band
        {
            public int Height;
            public long Used;
            public readonly List<Item> Items = new List<Item>();
            public readonly List<Rect> Free = new List<Rect>();
            public long GapArea;
        }

        internal sealed class Layout
        {
            public List<Band> Bands = new List<Band>();
            public int Length;
            public int Panels;
            public int ItemCount;
            /// <summary>Kısa boy önce gelir; eşitse az parça, sonra az enine kesim.</summary>
            public bool BetterThan(Layout? o)
            {
                if (o == null) return true;
                if (Length != o.Length) return Length < o.Length;
                if (Panels != o.Panels) return Panels < o.Panels;
                return Bands.Count < o.Bands.Count;
            }
        }

        /// <summary>Tek denemenin ayarları; arama bunları bozarak ilerler.</summary>
        internal sealed class Genome
        {
            public double[] Weight = null!;      // tür başına öncelik
            public int[] Option = null!;         // bölünen iş başına bölme seçeneği
            public double[] BlockKey = null!;    // bölünen kopyaların sırası
            public double LeadBias, ExactBonus;
            public int SplitMode;                // 0: büyük artığı koru, 1: önce boyuna, 2: önce enine
            public Genome Clone() => new Genome
            {
                Weight = (double[])Weight.Clone(), Option = (int[])Option.Clone(), BlockKey = (double[])BlockKey.Clone(),
                LeadBias = LeadBias, ExactBonus = ExactBonus, SplitMode = SplitMode
            };
        }

        private const int MaxLeads = 10;
        private readonly int _u, _gap;
        private readonly WholeType[] _types;
        private readonly TiledCopy[] _tiled;
        private readonly int _groups;
        private Genome _g = null!;
        private int[] _left = null!;

        public Packer(int usable, int gap, WholeType[] types, TiledCopy[] tiled)
        {
            _u = usable; _gap = gap; _types = types; _tiled = tiled;
            _groups = tiled.Length == 0 ? 0 : tiled.Max(t => t.OptionGroup) + 1;
        }

        public Layout Search(int iterations, int seed)
        {
            var rnd = new Random(seed);
            Layout? best = null; Genome? bestG = null;
            int stale = 0;
            long lower = LowerBound();
            for (int i = 0; i < iterations; i++)
            {
                // Başta geniş tarama, sonra en iyinin çevresinde iyileştirme.
                bool explore = bestG == null || i < iterations / 4 || rnd.Next(5) == 0;
                Genome g = explore ? RandomGenome(rnd, i) : Mutate(bestG!, rnd);
                Layout l = Decode(g);
                if (l.BetterThan(best)) { best = l; bestG = g; stale = 0; }
                else stale++;
                if (best!.Length <= lower && best.Panels == 0) break;
                if (_types.Length <= 1 && _tiled.Length <= 1 && stale > 60) break;
            }
            return best!;
        }

        /// <summary>Hiçbir dizilimin altına inemeyeceği boy (alan hesabı).</summary>
        public long LowerBound()
        {
            double area = 0;
            foreach (var t in _types) area += t.Count * (double)(t.Spec.W + _gap) * (t.Spec.H + _gap);
            foreach (var t in _tiled) area += (double)(t.Spec.W + _gap) * (t.Spec.H + _gap);
            return (long)Math.Ceiling(area / (_u + _gap)) - _gap;
        }

        private Genome RandomGenome(Random r, int i)
        {
            var g = new Genome
            {
                Weight = new double[_types.Length], Option = new int[_groups], BlockKey = new double[_tiled.Length],
                LeadBias = i == 0 ? 0.2 : r.NextDouble() * 0.8,
                ExactBonus = i == 0 ? 0.3 : r.NextDouble() * 0.8,
                SplitMode = i % 3
            };
            double noise = i < 3 ? 0 : r.NextDouble();
            for (int k = 0; k < g.Weight.Length; k++) g.Weight[k] = 1 + noise * (r.NextDouble() - 0.5);
            for (int k = 0; k < g.BlockKey.Length; k++) g.BlockKey[k] = i < 3 ? k : r.NextDouble() * _tiled.Length;
            var sizes = GroupSizes();
            for (int k = 0; k < _groups; k++) g.Option[k] = i < 2 ? Math.Min(i, sizes[k] - 1) : r.Next(sizes[k]);
            return g;
        }

        private Genome Mutate(Genome b, Random r)
        {
            var g = b.Clone();
            int changes = 1 + r.Next(3);
            for (int c = 0; c < changes; c++)
            {
                switch (r.Next(6))
                {
                    case 0: g.LeadBias = r.NextDouble() * 0.8; break;
                    case 1: g.ExactBonus = r.NextDouble() * 0.8; break;
                    case 2: g.SplitMode = r.Next(3); break;
                    case 3: if (_groups > 0) { int k = r.Next(_groups); g.Option[k] = r.Next(GroupSizes()[k]); } break;
                    case 4: if (_tiled.Length > 0) g.BlockKey[r.Next(_tiled.Length)] = r.NextDouble() * _tiled.Length; break;
                    default: break;
                }
                if (_types.Length > 0) g.Weight[r.Next(_types.Length)] *= 0.5 + r.NextDouble();
            }
            return g;
        }

        private int[]? _groupSizes;
        private int[] GroupSizes()
        {
            if (_groupSizes != null) return _groupSizes;
            var s = new int[_groups];
            foreach (var t in _tiled) s[t.OptionGroup] = t.Options.Count;
            return _groupSizes = s;
        }

        private Layout Decode(Genome g)
        {
            _g = g;
            _left = _types.Select(t => t.Count).ToArray();
            var layout = new Layout();
            AddTiled(layout);
            while (_left.Any(c => c > 0)) layout.Bands.Add(NextBand());
            for (int i = 0; i < layout.Bands.Count; i++)
            {
                layout.Length += layout.Bands[i].Height + (i > 0 ? _gap : 0);
                layout.ItemCount += layout.Bands[i].Items.Count;
            }
            return layout;
        }

        // ---- Bölünen işler ------------------------------------------------------------------

        private void AddTiled(Layout layout)
        {
            var pending = Enumerable.Range(0, _tiled.Length).OrderBy(i => _g.BlockKey[i]).ToList();
            // Şeritte tek başına bekleyen uç parça; yanına başka bir işin uç parçası sığarsa paylaşırlar.
            Item? tail = null;
            while (pending.Count > 0)
            {
                int pick = 0; bool flip = false, share = false; int bestSave = 0;
                if (tail != null)
                    for (int k = 0; k < pending.Count; k++)
                    {
                        var list = PanelsOf(pending[k]);
                        foreach (bool f in new[] { false, true })
                        {
                            var head = f ? list[list.Count - 1] : list[0];
                            if (Width(tail.Value) + _gap + Width(head) > _u) continue;
                            int save = Math.Min(Height(tail.Value), Height(head));
                            if (save > bestSave) { bestSave = save; pick = k; flip = f; share = true; }
                        }
                    }
                var panels = PanelsOf(pending[pick]);
                pending.RemoveAt(pick);
                // Paylaşacak kimse yoksa dar parçayı sona al ki bir sonraki iş yanına gelebilsin.
                if (!share) flip = pending.Count > 0 && Width(panels[0]) < Width(panels[panels.Count - 1]);
                if (flip) panels.Reverse();
                layout.Panels += panels.Count;

                int start = 0;
                if (tail != null)
                {
                    layout.Bands.Add(share ? PanelBand(tail.Value, panels[0]) : PanelBand(tail.Value, null));
                    tail = null;
                    if (share) start = 1;
                }
                for (int i = start; i < panels.Count - 1; i++) layout.Bands.Add(PanelBand(panels[i], null));
                if (start < panels.Count) tail = panels[panels.Count - 1];
            }
            if (tail != null) layout.Bands.Add(PanelBand(tail.Value, null));
        }

        private List<Item> PanelsOf(int tiled)
        {
            var t = _tiled[tiled];
            var o = t.Options[_g.Option[t.OptionGroup]];
            return Tiler.Pieces(t.Spec, o, t.Copy).Select(p => new Item { Type = -1, Piece = p, Rot = o.Rotated }).ToList();
        }

        private Band PanelBand(Item a, Item? second)
        {
            var band = new Band();
            if (second != null && Height(second.Value) > Height(a)) { var t = a; a = second.Value; second = t; }
            band.Height = Height(a);
            Put(band, a, 0, 0);
            int x = Width(a) + _gap;
            if (second != null)
            {
                Item b = second.Value;
                band.GapArea += (long)_gap * band.Height;
                Put(band, b, x, 0);
                FillNext(band, new Rect(x, Height(b) + _gap, Width(b), band.Height - Height(b) - _gap), (long)_gap * Width(b));
                x += Width(b) + _gap;
            }
            FillNext(band, new Rect(x, 0, _u - x, band.Height), (long)_gap * band.Height);
            return band;
        }

        // ---- Bütün işler --------------------------------------------------------------------

        private Band NextBand()
        {
            var leads = new List<int>();
            for (int i = 0; i < _types.Length; i++) if (_left[i] > 0) leads.Add(i);
            if (leads.Count > MaxLeads)
                leads = leads.OrderByDescending(i => _types[i].Area * _g.Weight[i]).Take(MaxLeads).ToList();
            double maxArea = leads.Max(i => (double)_types[i].Area);

            Band? best = null; double bestScore = double.MinValue; int[]? bestLeft = null;
            int[] before = _left;
            foreach (int i in leads)
                foreach (bool rot in new[] { false, true })
                {
                    var t = _types[i];
                    if (rot ? !t.Fits90 || t.Spec.W == t.Spec.H && t.Fits0 : !t.Fits0) continue;
                    _left = (int[])before.Clone();
                    _left[i]--;
                    var band = new Band();
                    var it = new Item { Type = i, Rot = rot };
                    band.Height = Height(it);
                    Put(band, it, 0, 0);
                    int x = Width(it) + _gap;
                    FillNext(band, new Rect(x, 0, _u - x, band.Height), (long)_gap * band.Height);
                    double score = band.Used / ((double)_u * (band.Height + _gap))
                                   + _g.LeadBias * _g.Weight[i] * t.Area / maxArea;
                    if (score > bestScore) { bestScore = score; best = band; bestLeft = _left; }
                }
            _left = bestLeft!;
            return best!;
        }

        /// <summary>Kesimle ayrılan boş alanı doldurur; bir şey girerse aradaki kesim boşluğu da sayılır.</summary>
        private void FillNext(Band band, Rect r, long gapArea)
        {
            if (r.W <= 0 || r.H <= 0) return;
            int count = band.Items.Count;
            Fill(band, r);
            if (band.Items.Count > count) band.GapArea += gapArea;
        }

        private void Fill(Band band, Rect r)
        {
            int type = -1; bool rot = false; double best = 0;
            for (int i = 0; i < _types.Length; i++)
            {
                if (_left[i] <= 0) continue;
                var t = _types[i];
                for (int k = 0; k < 2; k++)
                {
                    bool turned = k == 1;
                    if (turned ? !t.Fits90 : !t.Fits0) continue;
                    int w = turned ? t.Spec.H : t.Spec.W, h = turned ? t.Spec.W : t.Spec.H;
                    if (w > r.W || h > r.H) continue;
                    double fit = Math.Max((double)w / r.W, (double)h / r.H);
                    double score = t.Area * _g.Weight[i] * (1 + _g.ExactBonus * fit * fit);
                    if (score > best) { best = score; type = i; rot = turned; }
                }
            }
            if (type < 0) { band.Free.Add(r); return; }

            _left[type]--;
            var item = new Item { Type = type, Rot = rot };
            Put(band, item, r.X, r.Y);
            int iw = Width(item), ih = Height(item);
            int restW = r.W - iw - _gap, restH = r.H - ih - _gap;
            bool lengthwise = _g.SplitMode == 1 || _g.SplitMode == 0 &&
                Math.Max((long)Math.Max(restW, 0) * r.H, (long)iw * Math.Max(restH, 0)) >=
                Math.Max((long)Math.Max(restW, 0) * ih, (long)r.W * Math.Max(restH, 0));
            if (lengthwise)
            {
                FillNext(band, new Rect(r.X, r.Y + ih + _gap, iw, restH), (long)_gap * iw);
                FillNext(band, new Rect(r.X + iw + _gap, r.Y, restW, r.H), (long)_gap * r.H);
            }
            else
            {
                FillNext(band, new Rect(r.X + iw + _gap, r.Y, restW, ih), (long)_gap * ih);
                FillNext(band, new Rect(r.X, r.Y + ih + _gap, r.W, restH), (long)_gap * r.W);
            }
        }

        private void Put(Band band, Item it, int x, int y)
        {
            it.X = x; it.Y = y;
            band.Items.Add(it);
            band.Used += (long)Width(it) * Height(it);
        }

        private int Width(Item it) => it.Piece != null
            ? it.Rot ? it.Piece.CropH : it.Piece.CropW
            : it.Rot ? _types[it.Type].Spec.H : _types[it.Type].Spec.W;

        private int Height(Item it) => it.Piece != null
            ? it.Rot ? it.Piece.CropW : it.Piece.CropH
            : it.Rot ? _types[it.Type].Spec.W : _types[it.Type].Spec.H;
    }
}
