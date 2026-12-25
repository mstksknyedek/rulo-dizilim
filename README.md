# Rulo Dizilim

Baskı işlerini malzemeye göre ayıran, uygun rulo enini seçen ve boydan boya kesime uygun dizen motor.

İki yüzü vardır: atölyede kullanılan **operatör programı** ve denemeler için **komut satırı aracı**.

## Operatör programı

`src/RuloDizilim.Program`, Windows'ta çalışan tek bir `RuloDizilim.exe` üretir. CorelDRAW bilgisayarda kurulu olmalıdır,
ama operatör onu görmez: program dosyanın geçici bir kopyasını arka planda açar, her işin resmini gösterip malzemesini
sorar, işleri dizer. Özgün dosyaya yazmaz.

- Tasarımcının parçanın üstüne yazdığı notu ("2 ADET 200X70 FOLYO") okur: malzeme ve adet önerilir, ölçü çizimle
  karşılaştırılır. Emin olunmayan iş sorulur. Kurallar `Program/Notes.cs` içindedir.
- Yazıları eğriye çevrilmiş dosyada notlar resminden okunur (`Program/Sight.cs`); internet gerekmez. Harfleri tanıyan küçük ağ
  `tools/harf` ile eğitilir ve `harf.bin` olarak exe'nin içine girer. İyi seçilemeyen not sorulur.
- Soru ekranında iş, çizimde üstünde duran yazılarla birlikte gösterilir; hiçbir şey okunamasa da operatör yazıyı görür.
- Tek bir başlık ("FOLYO BASKI") altında yan yana ve alt alta duran bütün parçalar o malzemeyi alır; her parçanın üstündeki adet
  yalnızca onundur. Başlıktaki toplam ("31 ADET") ve dosya adındaki adet, parçaların toplamıyla karşılaştırılır; tutmazsa uyarılır.
- Gruplanmamış işler de bulunur: renk verilmiş şekil, tek başına resim, üst üste konmuş nesneler (`Program/Pieces.cs`).
  Üstünde baskı yazısı olmayan resim ve şekiller basılmaz ama kontrol ekranında ayrı bölümde gösterilir; boş çizgiler ve 3 cm'den küçük yazısız parçalar yalnızca sayılır.
- İlk ekranda birkaç iş kutucuğuyla işaretlenip birlikte hazırlanır: hepsi aynı rulolara dizilir, tek klasöre yazılır. Hangi parçanın hangi işe ait olduğu
  ekranda ve raporda harfle gösterilir, baskı dosyasına bir şey yazılmaz.
- Dizilim onaylanınca her çıktı sayfası için 1:1 ölçekte bir baskı dosyası yazar: CMYK TIFF, LZW. Resimler CorelDRAW'dan
  doğrudan baskı çözünürlüğünde alınır, sonradan büyütülüp küçültülmez. Sayfalar en çok 5 metredir ve yalnızca işlerin
  arasından bölünür; 5 metreden uzun tek parça bölünmez, dosyası o boyda olur. Çözünürlük malzemeye göre ayarlanır
  (folyo ve kumlama 200, one way ve branda 150, mesh 100 dpi)
  ve her kayıttan önce, dosya boyutu anında gösterilerek yeniden sorulur. Kod `Program/PrintFile.cs` ve `Program/Tiff.cs` içindedir.
- Geri düğmesi her ekranda üst şeritte, aynı yerdedir. Dosya açılırken ya da baskı dosyası hazırlanırken basılırsa iş durdurulur, o ana kadar yazılan dosyalar silinir.
- Önerilen rulo elde yoksa dizilim ekranında başka en seçilir; işlerin tamamı o ene yeniden dizilir. Her enin metresi, firesi ve ek yeri düğmesinde yazar.
- Dpi yalnızca keskinliği ve dosya boyutunu değiştirir. Yazılan her TIFF diskten okunup ölçülür: dosyanın ya da içindeki bir parçanın santimetresi 1 noktadan fazla saparsa dosya baskıya verilmez. CorelDRAW'un verdiği resim de en çok 3 nokta ya da 1 mm sapabilir.
- İşler arası kesim boşluğu dizilim ekranında malzeme başına değiştirilebilir; başlangıç 0 cm'dir (dip dibe, tek kesim).
- İlk ekranda her dosyanın bütün işlerini gösteren bir resim durur; basınca büyür, yanında grafikerin yazdıkları ve baskıdan sonra gerekenler (5 mm dekota, laminasyon, kuşgözü) görünür. Resimler program açılınca kimse basmadan sırayla alınır, yüzdesi üstünde yazar; CorelDRAW açık olsa da alınır, yalnızca o anda önde olan pencere CorelDRAW ise beklenir ve dosya değişene kadar saklanır
- İlk ekranda solda klasördeki işler (önizleme, baskı dosyası alındı mı, sonradan değişti mi), sağda baskı dosyası alınmış işler
  ve günün metre toplamı durur. Kayıt `%LOCALAPPDATA%\RuloDizilim\gecmis.json` içindedir, her bilgisayarda ayrıdır; yoksa çıktı
  klasöründen yeniden kurulur. Kod `Program/History.cs` içindedir.
- Ayarlar (iş klasörü, malzemeler, rulo enleri, paylar) şifreli "Usta ayarları" sayfasındadır.
- Sonuçlar `Belgeler\Rulo Dizilim`, ayarlar ve `gunluk.txt` `%LOCALAPPDATA%\RuloDizilim` klasöründedir.
  Şifre unutulursa `ayarlar.json` silinir.
- `RuloDizilim.exe --deneme`: CorelDRAW olmadan, uydurma işlerle dener.

Windows 7 SP1, 10 ve 11'de çalışır; .NET Framework 4.7.2 ya da yenisi gerekir (Windows 10 ve 11'de hazır gelir).
Ekran için Edge, Chrome ya da Firefox gerekir; Internet Explorer yetmez.

```bash
dotnet publish src/RuloDizilim.Program -c Release -f net472 -p:DebugType=none -o yayin
```

Yalnızca `yayin/RuloDizilim.exe` dağıtılır, kitaplıklar içindedir. Aynı kod `net8.0` ile de derlenir: testler ve
`--deneme` kipi Linux'ta da çalışır. İki tarafın farkları `src/Ortak/Eski.cs` içindedir.

## Komut satırı aracı

.NET 8 SDK gerekir.

```bash
dotnet run -f net8.0 --project src/RuloDizilim.Cli -- ornek/kurallar.json ornek/isler.csv cikti
```

`cikti/rapor.html` operatör raporudur, `cikti/sonuc.json` yerleşim koordinatlarını içerir.
Bir hata varsa çıktı yazılmaz ve çıkış kodu sıfırdan farklı olur.

İş listesini CorelDRAW dosyasından çıkarmak için: [`corel/`](corel/README.md).

**İş listesi** (noktalı virgülle ayrılmış, ölçüler cm):

| Sütun | Değer |
|---|---|
| `ad`, `malzeme`, `en`, `boy` | Zorunlu. `malzeme` için `-` yazılırsa satır basılmaz |
| `adet` | Boşsa 1 |
| `dondurme` | `evet` / `hayır`; boşsa malzemenin kuralı |
| `yon` | `yanyana` / `ustuste`; boşsa ucuz olan |
| `esit` | `evet`: eşit parçalara böl |
| `bol` | `hayır`: bu iş bölünmesin |
| `kalan` | `sol`: kalan parça solda/altta olsun |

**Kurallar:** `ornek/kurallar.json`. Örnekteki paylar başlangıç değeridir, atölyede ölçülüp düzeltilmelidir.
`m2Fiyati` bütün enlerde varsa maliyete, yoksa m²'ye göre karşılaştırılır.

## Kurallar

1. Malzemeler aynı ruloda karışmaz.
2. Her dizilim, bir kenardan karşı kenara giden düz kesimlerle ayrılabilir.
3. Büyük işlerde rulo eni, bölme yönü ve parça sayısı birlikte denenir.
4. Bölme "tam en ve kalan"dır; iş bazında eşit parça seçilebilir. Kalan parça 30 cm'den dar olmaz.
5. Bindirme fazlalığı soldaki parçanın sağ, alttaki parçanın üst kenarındadır. Sağdaki ve üstteki parça üste gelir.
6. Bir işin parçaları aynı ruloda, aynı yönde ve art arda basılır.
7. İki farklı rulo eni kullanmak, malzemede en az %3 kazandırıyorsa önerilir.
8. En ucuzdan %10'dan az pahalı olan seçenekler içinde ek yeri en az olan önerilir. Bu, hem rulo eni hem bölme yönü
   için geçerlidir. Oran malzeme bazında `azEkIcinFarkYuzde` ile değişir; `0` hep en ucuzu önerir.
9. `LayoutValidator` her dizilimi yeniden denetler; giren ve yerleşen iş sayısı tutmazsa çıktı verilmez.

## Kod

| Dosya | Görev |
|---|---|
| `Core/Tiler.cs` | Büyük işi parçalara böler |
| `Core/Packer.cs` | Tek rulo eninde dizer |
| `Core/Optimizer.cs` | Enleri karşılaştırır, işleri enlere paylaştırır |
| `Core/LayoutValidator.cs` | Sonucu üreten koddan bağımsız denetler |
| `corel/RuloDizilim.bas` | CorelDRAW'daki grupları iş listesine çeviren makro |
| `Cli/` | Dosya okuma, HTML rapor, JSON sonuç |
| `Program/CorelSource.cs` | CorelDRAW'dan grupları ve resimlerini okur |
| `Program/Pieces.cs` | Sayfadaki nesnelerden hangilerinin tek iş olduğunu bulur |
| `Program/Notes.cs` | Notlardan malzeme ve adedi okur, işlere dağıtır |
| `Program/Station.cs` | Operatörün iş akışı |
| `Program/LocalServer.cs` | Ekranın konuştuğu yerel web sunucusu |
| `Program/ekran.html` | Operatörün gördüğü ekran |

```bash
dotnet test tests/RuloDizilim.Tests -f net8.0   # Windows'ta -f olmadan iki derleme de sınanır
```

## Henüz yok

Kesim çizgileri ve krosları, kuşgözü yerleri, gerçek şekil dizilimi.
