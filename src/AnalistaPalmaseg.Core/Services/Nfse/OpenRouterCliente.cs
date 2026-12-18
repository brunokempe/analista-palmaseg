using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>
/// Chamada ao endpoint de chat do OpenRouter (/chat/completions, formato OpenAI).
/// Devolve o corpo da resposta já conferido: erros (inclusive os que vêm com HTTP 200) viram exceção em português.
/// </summary>
public class OpenRouterCliente(NfseOptions options)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    public string? Chave =>
        string.IsNullOrWhiteSpace(options.ChaveApiOpenRouter)
            ? Environment.GetEnvironmentVariable("OPENROUTER_API_KEY")
            : options.ChaveApiOpenRouter;

    public async Task<JsonObject> ChatAsync(JsonObject corpo, CancellationToken ct)
    {
        var chave = Chave;
        if (string.IsNullOrWhiteSpace(chave))
            throw new InvalidOperationException(
                "Falta a chave da API do OpenRouter. Configure Nfse:ChaveApiOpenRouter no appsettings desta estação " +
                "ou a variável de ambiente OPENROUTER_API_KEY.");

        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(options.UrlOpenRouter), "chat/completions"))
        {
            Content = new StringContent(corpo.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", chave);
        req.Headers.TryAddWithoutValidation("X-OpenRouter-Title", "Gestor NFS-e");

        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(req, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("A IA demorou demais para responder. Tente de novo.");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"Sem conexão com o OpenRouter: {ex.Message}");
        }

        using (resp)
        {
            var texto = await resp.Content.ReadAsStringAsync(ct);
            JsonObject? json = null;
            try { json = JsonNode.Parse(texto) as JsonObject; } catch (System.Text.Json.JsonException) { }

            var erro = json?["error"] as JsonObject
                       ?? (json?["choices"] as JsonArray)?.FirstOrDefault()?["error"] as JsonObject;
            if (!resp.IsSuccessStatusCode || erro is not null)
                throw new InvalidOperationException(Mensagem(resp.StatusCode, erro, resp.Headers.RetryAfter));
            return json ?? throw new InvalidOperationException("O OpenRouter devolveu uma resposta que não é JSON.");
        }
    }

    public static string Mensagem(HttpStatusCode status, JsonObject? erro, RetryConditionHeaderValue? retry)
    {
        var codigo = erro?["code"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? (int)erro["code"]! : (int)status;
        var tipo = erro?["metadata"]?["error_type"]?.GetValue<string>();
        var detalhe = erro?["message"]?.GetValue<string>();
        return (codigo, tipo) switch
        {
            (401, _) or (_, "authentication") =>
                "A chave do OpenRouter foi recusada. Confira Nfse:ChaveApiOpenRouter no appsettings desta estação.",
            (402, _) or (_, "payment_required") =>
                "A conta do OpenRouter está sem créditos para este modelo. Use um modelo gratuito (\":free\") ou adicione créditos.",
            (429, _) or (_, "rate_limit_exceeded") =>
                "Limite de uso do modelo gratuito atingido (20 por minuto; 50 por dia sem créditos comprados). " +
                (retry?.Delta is { } d ? $"Tente de novo em {Math.Ceiling(d.TotalSeconds)} s." : "Tente de novo mais tarde."),
            (_, "context_length_exceeded") => "O conteúdo ficou grande demais para o modelo. Divida o arquivo ou faça uma pergunta menor.",
            (_, "content_policy_violation" or "refusal") => "O modelo recusou o pedido. Reformule.",
            (404, _) or (503, _) =>
                "O modelo configurado não está disponível no OpenRouter agora. Se for um modelo gratuito, confira em " +
                "openrouter.ai/settings/privacy se os modelos gratuitos estão liberados para a conta, ou troque o modelo." +
                (detalhe is null ? "" : $" ({detalhe})"),
            _ => $"Erro do OpenRouter ({codigo}){(detalhe is null ? "" : ": " + detalhe)}",
        };
    }

    /// <summary>Texto da 1ª escolha da resposta (content pode vir nulo, em texto ou em partes).</summary>
    public static string TextoDaResposta(JsonObject resposta)
    {
        var conteudo = resposta["choices"]?[0]?["message"]?["content"];
        return conteudo switch
        {
            null => string.Empty,
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonArray partes => string.Concat(partes.Select(p => p?["text"]?.GetValue<string>() ?? "")),
            _ => string.Empty,
        };
    }

    public static string? MotivoFim(JsonObject resposta) => resposta["choices"]?[0]?["finish_reason"]?.GetValue<string>();

    public static (int Entrada, int Saida) Uso(JsonObject resposta) =>
        ((int?)resposta["usage"]?["prompt_tokens"] ?? 0, (int?)resposta["usage"]?["completion_tokens"] ?? 0);
}
