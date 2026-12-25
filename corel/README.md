# CorelDRAW iş listesi makrosu

Açık dosyadaki grupların ad, en ve boyunu okuyup `isler.csv` biçiminde yazar. Çizimi değiştirmez.

## Kurulum (bir kez)

1. CorelDRAW'da `Alt+F11` ile makro düzenleyicisini açın.
2. Soldaki listeden **GlobalMacros** projesini seçin.
3. **File > Import File** ile `RuloDizilim.bas` dosyasını alın ve kaydedin.

## Kullanım

1. İlk denemeyi dosyanızın bir kopyasında yapın.
2. Makro düzenleyicisinde imleci `ListeyiYaz` içine getirip `F5`'e basın.
3. Liste, çizimin yanına `<dosya adı>-isler.csv` olarak yazılır. Var olan listenin üzerine yazılmaz.
4. Excel'de `malzeme` ve `adet` sütunlarını doldurun.

**Malzemeyi CorelDRAW'da vermek isterseniz:** Aynı malzemeye basılacak grupları seçin, `MalzemeAta` makrosunu
çalıştırıp malzeme adını yazın. Her malzeme için tekrarlayın, en son `ListeyiYaz`'ı çalıştırın.
Atamalar CorelDRAW kapanınca silinir.

Basılmayacak gruplar (logo, ölçü yazısı) için malzeme adına `-` yazın. Boş bırakılan grup çıktıyı durdurur.

## Listeye girenler

- Her sayfadaki en üst düzey gruplar girer; grubun içindeki alt gruplar ayrı sayılmaz.
- Grup dışındaki nesneler ve gizli ya da yazdırılmayan katmanlar atlanır, sayıları listenin altına yazılır.
- Ölçü, dış çizgi kalınlığı hariç grup ölçüsüdür. Çizgi ölçüyü değiştiriyorsa listenin altında belirtilir.
- Adı olmayan gruplar yukarıdan aşağı, soldan sağa numaralanır.

## Durum

Makronun mantığı LibreOffice'in VBA uyumlu motorunda sahte bir çizimle denendi. `ListeyiYaz`, CorelDRAW 2019'da gerçek bir dosyayla çalıştırıldı.
