using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public sealed record AiResult(bool Ok, string Text, string? Error = null)
{
    public static AiResult Fail(string error) => new(false, "", error);
}

public interface IAiClient
{
    bool IsConfigured { get; }
    /// <summary>Alanlar önce <see cref="AiPayload.Minimize"/> allow-list'inden geçer (NFR-GIZ-01).</summary>
    Task<AiResult> CompleteAsync(AiPurpose purpose, string instruction, IEnumerable<AiField> fields, CancellationToken ct = default);
    /// <summary>Taranmış belge/fotoğraftan metin okur (FR-BIL-08). Yalnızca kullanıcı onayıyla çağrılmalıdır.</summary>
    Task<AiResult> OcrAsync(byte[] image, string mediaType, CancellationToken ct = default);
}

/// <summary>
/// Claude Messages API istemcisi. Anahtar yoksa ya da sağlayıcıya erişilemezse anlaşılır bir durum mesajı döner;
/// form ve temel filtre işlemleri bundan etkilenmez (NFR-AI-02).
/// </summary>
public sealed class AnthropicClient : IAiClient
{
    private readonly HttpClient _http;
    private readonly string? _key;
    private readonly string _model;
    private readonly ILogger<AnthropicClient> _log;

    public AnthropicClient(HttpClient http, IConfiguration cfg, ILogger<AnthropicClient> log)
    {
        _http = http;
        _log = log;
        // Anahtar yalnızca CLAUDE_API_KEY ortam değişkeninden okunur; dosyaya yazılmaz.
        _key = Environment.GetEnvironmentVariable("CLAUDE_API_KEY");
        _model = cfg["Ai:Model"] ?? "claude-sonnet-5-6";
        _http.BaseAddress = new Uri(cfg["Ai:BaseUrl"] ?? "https://api.anthropic.com/");
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_key);

    public async Task<AiResult> CompleteAsync(AiPurpose purpose, string instruction, IEnumerable<AiField> fields, CancellationToken ct = default)
    {
        var minimized = AiPayload.Minimize(purpose, fields);
        return await SendAsync(instruction, new JsonArray { new JsonObject { ["type"] = "text", ["text"] = AiPayload.Render(minimized) } }, ct);
    }

    public async Task<AiResult> OcrAsync(byte[] image, string mediaType, CancellationToken ct = default)
    {
        var content = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = mediaType, ["data"] = Convert.ToBase64String(image) },
            },
            new JsonObject { ["type"] = "text", ["text"] = "Bu görseldeki tüm okunabilir metni olduğu gibi yaz. Yorum ekleme." },
        };
        return await SendAsync("Sen bir OCR aracısın. Yalnızca görseldeki metni döndür.", content, ct);
    }

    private async Task<AiResult> SendAsync(string system, JsonArray content, CancellationToken ct)
    {
        if (!IsConfigured)
            return AiResult.Fail("Yapay zekâ sağlayıcısı yapılandırılmamış (CLAUDE_API_KEY ortam değişkeni tanımlı değil). Form ve filtre işlemleri kullanılabilir.");
        try
        {
            var body = new JsonObject
            {
                ["model"] = _model,
                ["max_tokens"] = 1024,
                ["system"] = system,
                ["messages"] = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = content } },
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, "v1/messages") { Content = JsonContent.Create(body) };
            req.Headers.Add("x-api-key", _key);
            req.Headers.Add("anthropic-version", "2023-06-01");
            using var resp = await _http.SendAsync(req, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("AI sağlayıcı hatası {Status}", (int)resp.StatusCode);
                return AiResult.Fail("Yapay zekâ sağlayıcısı şu an yanıt vermiyor. Daha sonra tekrar deneyin.");
            }
            var text = JsonNode.Parse(json)?["content"]?.AsArray()
                .Select(n => n?["text"]?.GetValue<string>()).FirstOrDefault(t => t is not null) ?? "";
            return new AiResult(true, text.Trim());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.LogWarning(ex, "AI sağlayıcıya erişilemedi");
            return AiResult.Fail("Yapay zekâ sağlayıcısına erişilemiyor. Form ve filtre işlemleri kullanılabilir.");
        }
    }
}
