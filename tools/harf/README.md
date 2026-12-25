# Harf tanıyan ağ

`src/RuloDizilim.Program/harf.bin` bu betikle üretilir. Program çalışırken gerekmez; yalnızca yeni yazı tipi ya da işaret eklenecekse çalıştırılır.

```bash
pip install numpy pillow fonttools brotli
```

`ttf/` klasörüne [Fontsource](https://fontsource.org) ailelerinin `*-latin-*` ve `*-latin-ext-*` dosyaları ttf olarak konur
(açık lisanslı: OFL, Apache). Yazı tipleri bu depoda yoktur; `harf.bin` yalnızca öğrenilmiş sayılardır.

```bash
python3 egit.py veri
```

Altı aileyi ayırıp hiç görmediği yazılarda dener (harflerin yaklaşık %98,5'i):

```bash
python3 egit.py ayir deneme.bin
```

```bash
python3 egit.py hepsi ../../src/RuloDizilim.Program/harf.bin
```

Harfin 20×20'ye indirilişi `egit.py` içindeki `ozellik` ile `Sight.Features`'ta aynı kalmalıdır.
