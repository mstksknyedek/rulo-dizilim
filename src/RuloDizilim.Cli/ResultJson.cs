using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace RuloDizilim.Cli;

/// <summary>Makinece okunacak sonuç. Tüm ölçüler santimetredir.</summary>
public static class ResultJson
{
    public static string Write(NestingResult result)
    {
        var doc = new
        {
            uyarilar = result.Warnings,
            malzemeler = result.Materials.Select(m => new
            {
                kod = m.Material.Id, ad = m.Material.Name, notlar = m.Notes,
                secenekler = m.Candidates.Select((c, i) => new
                {
                    onerilen = c == m.Suggested, secilen = i == 0, toplamM2 = R(c.TotalM2, 3), firePct = R(c.WastePercent, 1), tutar = c.Cost is double t ? R(t, 2) : (double?)null,
                    bolunenParca = c.PanelCount, ekYeri = c.SeamCount, stokYeterli = c.StockSufficient,
                    rulolar = c.Rolls.Select(l => new
                    {
                        enCm = l.Roll.WidthCm, boyCm = R(l.LengthCm, 2),
                        // Yerleşim yalnızca seçilen (ilk) seçenek için yazılır; konumlar rulonun sol kenarından ve başından ölçülür.
                        parcalar = i > 0 ? null : l.Placements.Select(p => new
                        {
                            isId = p.Piece.Job.Id, ad = p.Piece.Label, kopya = p.Piece.Copy, parca = p.Piece.PanelNo, parcaSayisi = p.Piece.PanelCount,
                            solCm = R(l.Roll.EdgeLeftCm + Units.ToCm(p.X), 3), basCm = R(l.Roll.LeadStartCm + Units.ToCm(p.Y), 3),
                            enCm = R(Units.ToCm(p.W), 3), boyCm = R(Units.ToCm(p.H), 3), dondu90 = p.Rotated,
                            kirpma = new { solCm = Units.ToCm(p.Piece.CropX), altCm = Units.ToCm(p.Piece.CropY), enCm = Units.ToCm(p.Piece.CropW), boyCm = Units.ToCm(p.Piece.CropH) }
                        }),
                        sayfalar = i > 0 ? null : l.Sheets.Select(s => new { basCm = R(l.Roll.LeadStartCm + Units.ToCm(s.StartY), 3), boyCm = Units.ToCm(s.Length), hedeftenUzun = s.ExceedsTarget })
                    })
                })
            })
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) });
    }

    private static double R(double v, int digits) => Math.Round(v, digits);
}
