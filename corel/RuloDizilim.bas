Attribute VB_Name = "RuloDizilim"
' CorelDRAW gruplarindan is listesi (isler.csv) cikarir.
'
'   ListeyiYaz : dosyadaki butun gruplari ad, en ve boylariyla CSV dosyasina yazar.
'   MalzemeAta : (istege bagli) secili gruplara malzeme adi verir; ListeyiYaz bunu listeye ekler.
'
' Makro yalnizca okur: cizimdeki hicbir nesneyi degistirmez. Malzeme atamalari cizime degil bellege
' yazilir ve CorelDRAW kapaninca silinir.
'
' Dosya bilerek yalnizca ASCII karakter icerir; Turkce harfler ekranda Tr() ile olusturulur.
' Boylece kopyalayip yapistirirken ya da iceri aktarirken harfler bozulmaz.
Option Explicit

Private mMalzeme As Object   ' "dosya|StaticID" -> malzeme adi
Private mAdim As String      ' hata mesajinda gosterilen son adim

Public Sub ListeyiYaz()
    Dim doc As Object, eskiBirim As Long, birimDegisti As Boolean
    On Error GoTo Hata
    mAdim = "belge"
    If Documents.Count = 0 Then
        MsgBox Tr("~Once bir CorelDRAW dosyas~i a~c~in."), vbExclamation
        Exit Sub
    End If
    Set doc = ActiveDocument
    eskiBirim = doc.Unit
    birimDegisti = True
    doc.Unit = cdrCentimeter

    Dim satirlar() As Variant, adet As Long, gruplanmamis As Long, basilmayan As Long
    GruplariTopla doc, satirlar, adet, gruplanmamis, basilmayan
    doc.Unit = eskiBirim
    birimDegisti = False

    If adet = 0 Then
        MsgBox Tr("Bu dosyada bas~ilacak grup bulunamad~i.") & vbCrLf & _
               Tr("Grup d~i~s~inda ") & gruplanmamis & Tr(" nesne var."), vbExclamation
        Exit Sub
    End If

    mAdim = "liste"
    Dim metin As String, notlar As String, i As Long, malzemesiz As Long, ad As String
    Sirala satirlar, adet
    metin = "ad;malzeme;en;boy;adet;dondurme;yon" & vbCrLf
    For i = 1 To adet
        ad = satirlar(i)(4)
        If Len(ad) = 0 Then ad = "S" & satirlar(i)(0) & " Grup " & Format(i, "00")
        If Len(satirlar(i)(5)) = 0 Then malzemesiz = malzemesiz + 1
        metin = metin & ad & ";" & satirlar(i)(5) & ";" & Format(satirlar(i)(2), "0.00") & ";" & _
                Format(satirlar(i)(3), "0.00") & ";1;;" & vbCrLf
        If satirlar(i)(6) - satirlar(i)(2) > 0.05 Or satirlar(i)(7) - satirlar(i)(3) > 0.05 Then
            notlar = notlar & Tr("# Kontrol: ") & ad & Tr(" d~i~s ~cizgisiyle birlikte ") & _
                     Format(satirlar(i)(6), "0.00") & " x " & Format(satirlar(i)(7), "0.00") & " cm" & vbCrLf
        End If
    Next i
    If gruplanmamis > 0 Then notlar = notlar & Tr("# Kontrol: listeye girmeyen, grup d~i~s~inda ") & gruplanmamis & Tr(" nesne var") & vbCrLf
    If basilmayan > 0 Then notlar = notlar & Tr("# Kontrol: gizli veya yazd~ir~ilmayan katmandaki ") & basilmayan & Tr(" grup atland~i") & vbCrLf
    If OlcekFarkli(doc) Then notlar = notlar & Tr("# Kontrol: belgenin ~cizim ~ol~ce~gi 1:1 de~gil") & vbCrLf

    mAdim = "kayit"
    Dim yol As String
    yol = BosDosyaAdi(doc)
    Utf8Yaz yol, metin & notlar

    MsgBox adet & Tr(" grup listelendi.") & vbCrLf & _
           Tr("Malzemesi bo~s: ") & malzemesiz & vbCrLf & _
           Tr("Grup d~i~s~inda kalan nesne: ") & gruplanmamis & vbCrLf & _
           Tr("Atlanan (gizli/yazd~ir~ilmayan): ") & basilmayan & vbCrLf & vbCrLf & yol, vbInformation
    Exit Sub
Hata:
    Dim no As Long, aciklama As String
    no = Err.Number: aciklama = Err.Description
    On Error Resume Next
    If birimDegisti Then doc.Unit = eskiBirim
    HataGoster no, aciklama
End Sub

Public Sub MalzemeAta()
    On Error GoTo Hata
    mAdim = "secim"
    If Documents.Count = 0 Then
        MsgBox Tr("~Once bir CorelDRAW dosyas~i a~c~in."), vbExclamation
        Exit Sub
    End If
    Dim s As Object, secili As Object, adet As Long, malzeme As String
    Set secili = ActiveSelectionRange
    For Each s In secili
        If UstGrup(s) Then adet = adet + 1
    Next s
    If adet = 0 Then
        MsgBox Tr("~Once ayn~i malzemeye bas~ilacak gruplar~i se~cin."), vbExclamation
        Exit Sub
    End If

    malzeme = Temizle(InputBox(adet & Tr(" grup se~cili. Malzeme ad~i:"), Tr("Malzeme ata")))
    If Len(malzeme) = 0 Then Exit Sub
    If mMalzeme Is Nothing Then Set mMalzeme = CreateObject("Scripting.Dictionary")
    For Each s In secili
        If UstGrup(s) Then mMalzeme(Anahtar(ActiveDocument, s)) = malzeme
    Next s
    MsgBox adet & " grup: " & malzeme, vbInformation
    Exit Sub
Hata:
    HataGoster Err.Number, Err.Description
End Sub

' Her satir: 0 sayfa, 1 siralama anahtari, 2 en, 3 boy, 4 ad, 5 malzeme, 6 cizgili en, 7 cizgili boy
Private Sub GruplariTopla(doc As Object, satirlar() As Variant, adet As Long, gruplanmamis As Long, basilmayan As Long)
    Dim p As Object, s As Object, sayfa As Long, malzeme As String
    Dim x As Double, y As Double, w As Double, h As Double
    Dim x2 As Double, y2 As Double, w2 As Double, h2 As Double
    ReDim satirlar(1 To 64)
    For Each p In doc.Pages
        sayfa = sayfa + 1
        For Each s In p.Shapes
            mAdim = "sayfa " & sayfa & ", " & s.Name
            If Not UstGrup(s) Then
                gruplanmamis = gruplanmamis + 1
            ElseIf Not Basilir(s) Then
                basilmayan = basilmayan + 1
            Else
                s.GetBoundingBox x, y, w, h, False
                s.GetBoundingBox x2, y2, w2, h2, True
                malzeme = ""
                If Not mMalzeme Is Nothing Then
                    If mMalzeme.Exists(Anahtar(doc, s)) Then malzeme = mMalzeme(Anahtar(doc, s))
                End If
                adet = adet + 1
                If adet > UBound(satirlar) Then ReDim Preserve satirlar(1 To 2 * UBound(satirlar))
                ' Okuma sirasi: sayfa, yukaridan asagi (10 cm'lik siralar), soldan saga.
                satirlar(adet) = Array(sayfa, sayfa * 1E+12 - Int((y + h) / 10) * 1E+06 + x, w, h, _
                                       Temizle(s.Name), malzeme, w2, h2)
            End If
        Next s
    Next p
End Sub

Private Sub Sirala(satirlar() As Variant, adet As Long)
    Dim i As Long, k As Long, t As Variant
    For i = 2 To adet
        t = satirlar(i)
        k = i - 1
        Do While k >= 1
            If satirlar(k)(1) <= t(1) Then Exit Do
            satirlar(k + 1) = satirlar(k)
            k = k - 1
        Loop
        satirlar(k + 1) = t
    Next i
End Sub

' Baska bir grubun icindeki alt gruplar ayri is sayilmaz.
Private Function UstGrup(s As Object) As Boolean
    If s.Type = cdrGroupShape Then UstGrup = (s.ParentGroup Is Nothing)
End Function

Private Function Basilir(s As Object) As Boolean
    Basilir = s.Layer.Visible And s.Layer.Printable
End Function

Private Function Anahtar(doc As Object, s As Object) As String
    If s.StaticID = 0 Then Err.Raise vbObjectError + 1, , Tr("Grubun kimli~gi okunamad~i.")
    Anahtar = doc.FilePath & doc.FileName & "|" & s.StaticID
End Function

Private Function OlcekFarkli(doc As Object) As Boolean
    On Error Resume Next   ' eski surumlerde bu ozellik yoksa kontrol atlanir
    OlcekFarkli = Abs(doc.WorldScale - 1) > 0.0001
    If Err.Number <> 0 Then OlcekFarkli = False
End Function

' Noktali virgul ve satir sonu listeyi bozar; bastaki # satiri aciklama yapar.
Private Function Temizle(ByVal t As String) As String
    t = Replace(Replace(Replace(t, vbCr, " "), vbLf, " "), vbTab, " ")
    t = Trim(Replace(Replace(t, ";", ","), Chr(34), "'"))
    Do While Left(t, 1) = "#"
        t = Trim(Mid(t, 2))
    Loop
    Temizle = t
End Function

' Var olan listenin (belki elle doldurulmus) uzerine yazmaz: isler, isler-2, isler-3...
Private Function BosDosyaAdi(doc As Object) As String
    Dim fso As Object, klasor As String, kok As String, n As Long
    Set fso = CreateObject("Scripting.FileSystemObject")
    klasor = doc.FilePath
    If Len(klasor) = 0 Then klasor = CreateObject("WScript.Shell").SpecialFolders("Desktop")
    If Right(klasor, 1) <> "\" Then klasor = klasor & "\"
    kok = fso.GetBaseName(doc.FileName)
    If Len(kok) = 0 Then kok = "cizim"
    BosDosyaAdi = klasor & kok & "-isler.csv"
    n = 2
    Do While fso.FileExists(BosDosyaAdi)
        BosDosyaAdi = klasor & kok & "-isler-" & n & ".csv"
        n = n + 1
    Loop
End Function

Private Sub Utf8Yaz(yol As String, metin As String)
    Dim akis As Object
    Set akis = CreateObject("ADODB.Stream")
    akis.Type = 2
    akis.Charset = "utf-8"
    akis.Open
    akis.WriteText metin
    akis.SaveToFile yol, 1
    akis.Close
End Sub

Private Sub HataGoster(no As Long, aciklama As String)
    MsgBox Tr("Makro durdu, liste yaz~ilmad~i.") & vbCrLf & _
           "Hata " & no & ": " & aciklama & vbCrLf & _
           Tr("Ad~im: ") & mAdim & vbCrLf & _
           "CorelDRAW " & Application.VersionMajor & "." & Application.VersionMinor & vbCrLf & vbCrLf & _
           Tr("Bu pencerenin ekran g~or~unt~us~un~u g~onderin."), vbCritical
End Sub

Private Function Tr(ByVal t As String) As String
    t = Replace(Replace(t, "~i", ChrW(305)), "~I", ChrW(304))
    t = Replace(Replace(t, "~s", ChrW(351)), "~S", ChrW(350))
    t = Replace(Replace(t, "~g", ChrW(287)), "~G", ChrW(286))
    t = Replace(Replace(t, "~u", ChrW(252)), "~U", ChrW(220))
    t = Replace(Replace(t, "~o", ChrW(246)), "~O", ChrW(214))
    Tr = Replace(Replace(t, "~c", ChrW(231)), "~C", ChrW(199))
End Function
