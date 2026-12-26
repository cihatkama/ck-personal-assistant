using System.Text;
using UglyToad.PdfPig;

namespace MyLifeHub.Web.Services;

public static class PdfTools
{
    /// <summary>Metin katmanlı PDF'den sayfa sayfa metin çıkarır.</summary>
    public static List<string> ExtractPages(byte[] pdf)
    {
        var pages = new List<string>();
        try
        {
            using var doc = PdfDocument.Open(pdf);
            foreach (var p in doc.GetPages())
            {
                var words = p.GetWords().ToList();
                // Satırları, kelimelerin y konumuna göre yeniden kur.
                var lines = words.GroupBy(w => Math.Round(w.BoundingBox.Bottom / 3))
                                 .OrderByDescending(g => g.Key)
                                 .Select(g => string.Join(" ", g.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)));
                pages.Add(string.Join("\n", lines));
            }
        }
        catch { /* bozuk PDF: boş döner, çağıran taraf mesaj gösterir */ }
        return pages;
    }

    private static string ToWinAnsiSafe(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
            sb.Append(c switch
            {
                'ş' => 's', 'Ş' => 'S', 'ğ' => 'g', 'Ğ' => 'G', 'ı' => 'i', 'İ' => 'I',
                '’' or '‘' => '\'', '–' or '—' => '-', '₺' => 'T',
                _ when c < 256 => c,
                _ => '?',
            });
        return sb.ToString();
    }

    /// <summary>Basit, metin katmanlı PDF üretir (örnek belgeler ve tohum veri için). Sayfa başına satır listesi alır.</summary>
    public static byte[] Create(IEnumerable<IEnumerable<string>> pages)
    {
        var latin1 = Encoding.Latin1;
        var objects = new List<string>();
        var pageList = pages.Select(p => p.ToList()).ToList();
        // 1: katalog, 2: sayfalar, 3: font, sonra sayfa/içerik çiftleri
        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
        var kids = string.Join(" ", Enumerable.Range(0, pageList.Count).Select(i => $"{4 + i * 2} 0 R"));
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pageList.Count} >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        for (var i = 0; i < pageList.Count; i++)
        {
            var sb = new StringBuilder("BT /F1 12 Tf 14 TL 56 780 Td\n");
            foreach (var line in pageList[i])
            {
                var safe = ToWinAnsiSafe(line).Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
                sb.Append('(').Append(safe).Append(") Tj T*\n");
            }
            sb.Append("ET");
            var content = sb.ToString();
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
            objects.Add($"<< /Length {latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream");
        }

        using var ms = new MemoryStream();
        void Write(string s) { var b = latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = ms.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write($"{o:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }
}
