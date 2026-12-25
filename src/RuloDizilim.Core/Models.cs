using System;
using System.Collections.Generic;

namespace RuloDizilim
{
    /// <summary>Rulodan büyük iş nasıl bölünür.</summary>
    public enum SplitPolicy
    {
        /// <summary>Tam en parçalar ve bir kalan (atölyenin varsayılanı).</summary>
        FullPlusRemainder,
        /// <summary>Hepsi eşit parçalar.</summary>
        Equal
    }

    public enum SplitDirection
    {
        /// <summary>İki yön de denenir, ucuz olan seçilir.</summary>
        Auto,
        /// <summary>Parçalar yan yana gelir (birleşim yerleri dikey).</summary>
        SideBySide,
        /// <summary>Parçalar üst üste gelir (birleşim yerleri yatay).</summary>
        Stacked
    }

    /// <summary>Stoktaki bir rulo eni ve makine payları. Ölçüler santimetre.</summary>
    public sealed class RollSpec
    {
        public double WidthCm { get; set; }
        public double EdgeLeftCm { get; set; } = 1;
        public double EdgeRightCm { get; set; } = 1;
        public double LeadStartCm { get; set; }
        public double LeadEndCm { get; set; }
        /// <summary>Boşsa maliyet yerine harcanan m² karşılaştırılır.</summary>
        public double? PricePerM2 { get; set; }
        /// <summary>Elde kalan boy; boşsa sınırsız sayılır.</summary>
        public double? AvailableLengthCm { get; set; }
    }

    /// <summary>Bir malzemenin üretim kuralları. Farklı malzemeler asla aynı ruloda dizilmez.</summary>
    public sealed class MaterialRule
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>Tasarımdaki notlarda bu malzeme için geçen adlar; boşsa koda göre bilinenler kullanılır.</summary>
        public List<string>? NoteNames { get; set; }
        public List<RollSpec> Rolls { get; set; } = new List<RollSpec>();
        /// <summary>İki iş arasındaki kesim boşluğu.</summary>
        public double GapCm { get; set; } = 1;
        /// <summary>Net ölçünün her kenarına eklenen taşma.</summary>
        public double BleedCm { get; set; }
        /// <summary>Her kenara eklenen bitiş payı (kıvırma, dikiş).</summary>
        public double FinishCm { get; set; }
        /// <summary>Parça birleşimlerindeki bindirme. Fazlalık soldaki parçanın sağında, alttakinin üstündedir.</summary>
        public double OverlapCm { get; set; } = 1.5;
        /// <summary>Kalan parça bundan dar olamaz; açık bir önceki parçadan alınır.</summary>
        public double MinRemainderCm { get; set; } = 30;
        public SplitPolicy SplitPolicy { get; set; } = SplitPolicy.FullPlusRemainder;
        /// <summary>Daha az ek yeri olan seçenek, en ucuzdan bu yüzdeden daha az pahalıysa öne geçer. 0: hep en ucuz.</summary>
        public double FewerSeamsMaxExtraPercent { get; set; } = 10;
        public bool AllowRotation { get; set; } = true;
        /// <summary>Tek parçanın rulo boyunca en fazla uzunluğu; boşsa sınır yok.</summary>
        public double? MaxPieceLengthCm { get; set; }
        /// <summary>Baskı dosyasının çözünürlüğü; boşsa malzemenin bilinen değeri kullanılır.</summary>
        public int? PrintDpi { get; set; }
        /// <summary>Aynı kurallar, başka bir kesim boşluğuyla; asıl kural değişmez.</summary>
        public MaterialRule WithGap(double cm) { var m = (MaterialRule)MemberwiseClone(); m.GapCm = cm; return m; }
    }

    /// <summary>Bir baskı işi (CorelDRAW'daki bir grup). En/boy bitmiş net ölçüdür.</summary>
    public sealed class Job
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string MaterialId { get; set; } = "";
        public double WidthCm { get; set; }
        public double HeightCm { get; set; }
        public int Quantity { get; set; } = 1;

        // Aşağıdakiler boşsa malzemenin kuralı geçerlidir.
        public bool? AllowRotation { get; set; }
        public double? OverlapCm { get; set; }
        public double? BleedCm { get; set; }
        public double? FinishCm { get; set; }
        public SplitPolicy? SplitPolicy { get; set; }

        public bool AllowSplit { get; set; } = true;
        public SplitDirection SplitDirection { get; set; } = SplitDirection.Auto;
        /// <summary>Kalan parça sağda/üstte yerine solda/altta olsun.</summary>
        public bool RemainderAtStart { get; set; }
        /// <summary>Elle verilen dikey birleşim yerleri: net işin sol kenarından cm.</summary>
        public List<double>? VerticalSeamsCm { get; set; }
        /// <summary>Elle verilen yatay birleşim yerleri: net işin alt kenarından cm.</summary>
        public List<double>? HorizontalSeamsCm { get; set; }
    }

    public sealed class OptimizerOptions
    {
        /// <summary>Rulo eni başına deneme sayısı. Aynı sayı ve tohum her zaman aynı sonucu verir.</summary>
        public int Iterations { get; set; } = 1500;
        public int Seed { get; set; } = 1;
        /// <summary>Çıktı sayfası için hedef boy. PDF sayfası 508 cm ile sınırlıdır.</summary>
        public double MaxSheetLengthCm { get; set; } = 500;
        /// <summary>İki farklı en kullanmak en az bu kadar (%) kazandırmıyorsa önerilmez; rulo değiştirmek de iştir.</summary>
        public double MixedRollMinSavingPercent { get; set; } = 3;
        /// <summary>Artık parça listesine girecek en küçük kenar.</summary>
        public double MinOffcutCm { get; set; } = 40;
    }

    /// <summary>
    /// İşin basılacak bir parçası. Bölünmeyen işte tek parça vardır.
    /// Kırpma alanı (Crop*), taşma ve bitiş payı eklenmiş işin SOL ALT köşesinden ölçülür.
    /// Ölçü birimi <see cref="Units"/> (0,01 mm).
    /// </summary>
    public sealed class Piece
    {
        public Job Job { get; internal set; } = null!;
        /// <summary>Kaçıncı kopya (1'den başlar).</summary>
        public int Copy { get; internal set; }
        /// <summary>Montaj sırası: alttan üste, her sırada soldan sağa.</summary>
        public int PanelNo { get; internal set; }
        public int PanelCount { get; internal set; }
        public int Column { get; internal set; }
        public int Row { get; internal set; }
        public int CropX { get; internal set; }
        public int CropY { get; internal set; }
        public int CropW { get; internal set; }
        public int CropH { get; internal set; }

        public string Label
        {
            get
            {
                string s = Job.Name.Length > 0 ? Job.Name : Job.Id;
                if (Job.Quantity > 1) s += " #" + Copy;
                if (PanelCount > 1) s += " " + PanelNo + "/" + PanelCount;
                return s;
            }
        }
    }

    /// <summary>
    /// Rulodaki yerleşim. X: kullanılabilir alanın solundan, Y: baskının başlangıcından (rulo boyunca).
    /// Rotated ise tasarım saat yönünün tersine 90° döner.
    /// </summary>
    public sealed class Placement
    {
        public Piece Piece { get; internal set; } = null!;
        public int X { get; internal set; }
        public int Y { get; internal set; }
        public bool Rotated { get; internal set; }
        public int W => Rotated ? Piece.CropH : Piece.CropW;
        public int H => Rotated ? Piece.CropW : Piece.CropH;
    }

    public struct Rect
    {
        public int X, Y, W, H;
        public Rect(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }
        public long Area => (long)W * H;
    }

    /// <summary>Tek çıktı sayfası; enine kesim çizgilerinden bölünür, hiçbir iş ikiye ayrılmaz.</summary>
    public sealed class Sheet
    {
        public int StartY { get; internal set; }
        public int Length { get; internal set; }
        /// <summary>Tek bir parça hedef boydan uzunsa true olur; 1:1 PDF bu sayfada yetmeyebilir.</summary>
        public bool ExceedsTarget { get; internal set; }
    }

    /// <summary>Alanların m² dökümü. Toplamları harcanan malzemeye eşittir.</summary>
    public sealed class AreaBreakdown
    {
        public double NetM2 { get; internal set; }
        public double BleedAndFinishM2 { get; internal set; }
        public double OverlapM2 { get; internal set; }
        public double CutGapM2 { get; internal set; }
        /// <summary>Kenar tutucu payı ve rulo başı/sonu.</summary>
        public double MachineMarginM2 { get; internal set; }
        /// <summary>Yazılımın azaltmaya çalıştığı kısım.</summary>
        public double PlacementLossM2 { get; internal set; }
        public double TotalM2 { get; internal set; }
        public double WastePercent => TotalM2 <= 0 ? 0 : 100 * (1 - NetM2 / TotalM2);
    }

    /// <summary>Tek rulo eninde bitmiş dizilim.</summary>
    public sealed class RollLayout
    {
        public RollSpec Roll { get; internal set; } = null!;
        public List<Placement> Placements { get; internal set; } = new List<Placement>();
        public List<Sheet> Sheets { get; internal set; } = new List<Sheet>();
        /// <summary>Stoğa dönebilecek büyüklükteki boş alanlar.</summary>
        public List<Rect> Offcuts { get; internal set; } = new List<Rect>();
        /// <summary>Baş ve son payları hariç dizilim boyu.</summary>
        public int PackedLength { get; internal set; }
        public double LengthCm { get; internal set; }
        public AreaBreakdown Areas { get; internal set; } = new AreaBreakdown();
        public bool StockSufficient =>
            Roll.AvailableLengthCm == null || LengthCm <= Roll.AvailableLengthCm.Value + 1e-6;
    }

    /// <summary>Bir malzemenin bütün işlerini karşılayan seçenek (bir ya da birkaç rulo eni).</summary>
    public sealed class Candidate
    {
        public List<RollLayout> Rolls { get; internal set; } = new List<RollLayout>();
        public double TotalM2 { get; internal set; }
        /// <summary>Tüm enlerin fiyatı girilmişse tutar, yoksa null.</summary>
        public double? Cost { get; internal set; }
        public double WastePercent { get; internal set; }
        /// <summary>Bölünen işlerden doğan toplam parça sayısı.</summary>
        public int PanelCount { get; internal set; }
        /// <summary>Montajda yapılacak ek sayısı: her bölünen iş için parça sayısı eksi bir.</summary>
        public int SeamCount { get; internal set; }
        public bool StockSufficient { get; internal set; }
        public bool Mixed => Rolls.Count > 1;
        internal double Rank => Cost ?? TotalM2;
    }

    public sealed class MaterialResult
    {
        public MaterialRule Material { get; internal set; } = null!;
        /// <summary>İlk sıradaki uygulanacak olandır (öneri ya da kullanıcının seçtiği); kalanlar ucuzdan pahalıya sıralıdır.</summary>
        public List<Candidate> Candidates { get; internal set; } = new List<Candidate>();
        public Candidate Recommended => Candidates[0];
        /// <summary>Programın önerisi; kullanıcı başka rulo seçse de değişmez.</summary>
        public Candidate Suggested { get; internal set; } = null!;
        /// <summary>Rulo eni → işlerin tamamı yalnızca o ene basılırsa en iyi dizilim. İşlerin sığmadığı en listede yoktur.</summary>
        public IReadOnlyDictionary<double, Candidate> ByWidth { get; internal set; } = new Dictionary<double, Candidate>();

        /// <summary>Önerilen rulo elde yoksa: işlerin tamamını seçilen ene dizer. Bu ene sığmayan iş varsa false.</summary>
        public bool Choose(double widthCm)
        {
            if (!ByWidth.TryGetValue(widthCm, out var c)) return false;
            Candidates.Remove(c);
            Candidates.Insert(0, c);
            return true;
        }
        public List<string> Notes { get; internal set; } = new List<string>();
    }

    public sealed class NestingResult
    {
        public List<MaterialResult> Materials { get; internal set; } = new List<MaterialResult>();
        /// <summary>Çıktıyı durduran sorunlar. Boş değilse hiçbir dizilim kullanılmamalıdır.</summary>
        public List<string> Errors { get; internal set; } = new List<string>();
        public List<string> Warnings { get; internal set; } = new List<string>();
        public bool Ok => Errors.Count == 0;
    }

    /// <summary>Motorun iç birimi 0,01 mm'dir; tam sayı kullanmak yuvarlama kaynaklı çakışmaları önler.</summary>
    public static class Units
    {
        public const int PerCm = 1000;
        public static int FromCm(double cm) => checked((int)Math.Round(cm * PerCm, MidpointRounding.AwayFromZero));
        public static double ToCm(long u) => u / (double)PerCm;
        public static double ToM2(long areaUnits) => areaUnits / ((double)PerCm * PerCm * 10000);
    }
}
