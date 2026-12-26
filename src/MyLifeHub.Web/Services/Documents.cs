using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public sealed record UploadCheck(bool Ok, string? Error, string? Kind);

/// <summary>NFR-GUV-02: izin verilen dosya türü (uzantı + içerik imzası) ve 20 MB sınırı.</summary>
public static class UploadValidator
{
    public const long MaxBytes = 20L * 1024 * 1024;

    public static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "pdf", [".docx"] = "docx", [".csv"] = "csv", [".xlsx"] = "xlsx",
        [".png"] = "png", [".jpg"] = "jpg", [".jpeg"] = "jpg", [".txt"] = "txt", [".ics"] = "ics",
    };

    public static UploadCheck Check(string fileName, byte[] bytes, params string[] allowedKinds)
    {
        if (bytes.LongLength > MaxBytes) return new(false, "Dosya 20 MB sınırını aşıyor.", null);
        if (bytes.Length == 0) return new(false, "Dosya boş.", null);
        var ext = Path.GetExtension(fileName);
        if (!Extensions.TryGetValue(ext, out var kind)) return new(false, $"'{ext}' dosya türüne izin verilmiyor.", null);
        if (allowedKinds.Length > 0 && !allowedKinds.Contains(kind)) return new(false, $"Bu alanda '{ext}' dosyası kabul edilmez.", null);

        // Uzantısı değiştirilmiş çalıştırılabilir/uyumsuz içerik reddedilir.
        bool StartsWith(params byte[] sig) => bytes.Length >= sig.Length && bytes.Take(sig.Length).SequenceEqual(sig);
        var looksExecutable = StartsWith(0x4D, 0x5A) || StartsWith(0x7F, 0x45, 0x4C, 0x46) || StartsWith(0xCF, 0xFA, 0xED, 0xFE);
        if (looksExecutable) return new(false, "Dosya içeriği bildirilen türle uyuşmuyor (çalıştırılabilir dosya).", null);
        var ok = kind switch
        {
            "pdf" => StartsWith(0x25, 0x50, 0x44, 0x46),
            "docx" or "xlsx" => StartsWith(0x50, 0x4B),
            "png" => StartsWith(0x89, 0x50, 0x4E, 0x47),
            "jpg" => StartsWith(0xFF, 0xD8, 0xFF),
            _ => !bytes.Take(4096).Contains((byte)0), // metin türleri ikili veri içermemeli
        };
        return ok ? new(true, null, kind) : new(false, "Dosya içeriği uzantısıyla uyuşmuyor.", null);
    }
}

public static class DocxTools
{
    public static string ExtractText(byte[] docx)
    {
        try
        {
            using var ms = new MemoryStream(docx);
            using var doc = WordprocessingDocument.Open(ms, false);
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body is null) return "";
            var sb = new StringBuilder();
            foreach (var p in body.Descendants<Paragraph>())
                sb.AppendLine(p.InnerText);
            return sb.ToString();
        }
        catch { return ""; }
    }

    /// <summary>Her satırı ayrı paragraf olarak yazan düz DOCX (örnek CV için).</summary>
    public static byte[] FromLines(IEnumerable<string> lines)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body());
            foreach (var l in lines)
                main.Document.Body!.Append(new Paragraph(new Run(new Text(l) { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve })));
            main.Document.Save();
        }
        return ms.ToArray();
    }

    public static byte[] Create(string title, IEnumerable<(string Heading, IEnumerable<string> Lines)> sections, string? subtitle = null)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body());
            var body = main.Document.Body!;
            Paragraph P(string text, bool bold = false, int size = 22)
            {
                var rp = new RunProperties(new FontSize { Val = size.ToString() });
                if (bold) rp.Append(new Bold());
                return new Paragraph(new Run(rp, new Text(text) { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve }));
            }
            body.Append(P(title, true, 40));
            if (!string.IsNullOrWhiteSpace(subtitle)) body.Append(P(subtitle, false, 26));
            foreach (var (heading, lines) in sections)
            {
                var list = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                if (list.Count == 0) continue;
                body.Append(P(heading, true, 28));
                foreach (var l in list) body.Append(P(l));
            }
            main.Document.Save();
        }
        return ms.ToArray();
    }
}

public sealed class ParsedCv
{
    public string FullName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Bio { get; set; } = "";
    public List<string> Education { get; } = new();
    public List<string> Experience { get; } = new();
    public List<string> Skills { get; } = new();
}

/// <summary>FR-WEB-01: Metin katmanlı CV'den ad, unvan, eğitim, deneyim ve yetkinlikleri çıkarır. Bulunmayan alan boş kalır.</summary>
public static class CvParser
{
    private static readonly (string Key, string[] Headings)[] Sections =
    {
        ("education", new[] { "egitim", "egitim bilgileri", "education" }),
        ("experience", new[] { "deneyim", "is deneyimi", "tecrube", "is tecrubesi", "experience", "work experience" }),
        ("skills", new[] { "yetkinlikler", "beceriler", "yetenekler", "skills", "competencies" }),
        ("summary", new[] { "ozet", "hakkimda", "profil", "biyografi", "summary", "about" }),
    };

    public static ParsedCv Parse(string text)
    {
        var cv = new ParsedCv();
        var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) return cv;

        string? current = null;
        var summary = new List<string>();
        var header = new List<string>();
        foreach (var line in lines)
        {
            var key = HeadingKey(line);
            if (key is not null) { current = key; continue; }
            switch (current)
            {
                case "education": cv.Education.Add(Bullet(line)); break;
                case "experience": cv.Experience.Add(Bullet(line)); break;
                case "skills": cv.Skills.AddRange(Bullet(line).Split(new[] { ',', ';', '•', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                case "summary": summary.Add(line); break;
                default: header.Add(line); break;
            }
        }

        var email = Regex.Match(text, @"[\w.+-]+@[\w-]+\.[\w.-]+");
        if (email.Success) cv.Email = email.Value;
        var phone = Regex.Match(text, @"(?:\+?90|0)?[\s-]?\(?5\d{2}\)?[\s-]?\d{3}[\s-]?\d{2}[\s-]?\d{2}");
        if (phone.Success) cv.Phone = phone.Value.Trim();

        var contentHeader = header.Where(l => !l.Contains('@') && !Regex.IsMatch(l, @"\d{3}[\s-]?\d{2}[\s-]?\d{2}")).ToList();
        if (contentHeader.Count > 0) cv.FullName = contentHeader[0];
        if (contentHeader.Count > 1) cv.Title = contentHeader[1];
        cv.Bio = string.Join(" ", summary);
        return cv;
    }

    private static string? HeadingKey(string line)
    {
        var f = TurkishDateParser.Fold(line.TrimEnd(':').Trim());
        foreach (var (key, heads) in Sections)
            if (heads.Contains(f)) return key;
        return null;
    }

    private static string Bullet(string l) => l.TrimStart('-', '•', '*', '·', ' ');
}

public static class SampleFiles
{
    public const string SampleCvText =
@"Ahmet Özdemir
Strateji ve Planlama Uzmanı
ahmet.ozdemir@example.com
0532 000 00 00
Özet
Kamu hizmetlerinde stratejik planlama, performans izleme ve proje koordinasyonu.
Eğitim
Ankara Bilim Üniversitesi, Kamu Yönetimi Yüksek Lisans, 2014
Ankara Bilim Üniversitesi, Siyaset Bilimi ve Kamu Yönetimi Lisans, 2011
Deneyim
Strateji ve Planlama Uzmanı, Kamu Kurumu, 2018 - Günümüz
Proje Koordinatörü, Kalkınma Ajansı, 2014 - 2018
Yetkinlikler
Stratejik planlama, Performans izleme, Proje yönetimi, Veri analizi";

    public static byte[] SampleCvDocx() => DocxTools.FromLines(SampleCvText.Replace("\r", "").Split('\n'));

    public static string SampleStatementCsv()
    {
        var sb = new StringBuilder("Tarih;Açıklama;Tutar;Para Birimi\n");
        void Row(string d, string desc, string amt, string cur = "TRY") => sb.AppendLine($"{d};{desc};{amt};{cur}");
        foreach (var (m, mk) in new[] { (9, "3.980,00"), (10, "4.120,50"), (11, "4.340,00") })
        {
            Row($"03.{m:D2}.2026", "MİGROS ANKARA", mk);
            Row($"09.{m:D2}.2026", "ÖZEL KOLEJ KURS ÜCRETİ", "2.250,00");
            Row($"12.{m:D2}.2026", "AKARYAKIT OPET", "1.200,00");
            Row($"15.{m:D2}.2026", "BULUT DEPOLAMA 2TB", "129,00");
            Row($"27.{m:D2}.2026", "AILE VIDEO UYELIGI", "249,00");
        }
        Row("14.11.2026", "ELEKTRONİK MAĞAZA İADE", "-200,00");
        Row("21.11.2026", "YURTDIŞI ABONELİK", "20,00", "USD");
        Row("31.31.2026", "HATALI TARİHLİ SATIR", "10,00");
        return sb.ToString();
    }
}
