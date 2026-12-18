using System.Globalization;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Uma linha de comissão lida do extrato.</summary>
public record LinhaExtratoLida(
    string Segurado,
    string? Documento,
    string? Apolice,
    string? Endosso,
    string? Proposta,
    string? Parcela,
    string? Ramo,
    decimal? Premio,
    decimal? PercentualComissao,
    decimal ValorComissao);

/// <summary>O que a leitura do PDF devolve, antes de qualquer conferência.</summary>
public record ExtratoLido(
    string? Seguradora,
    string? CnpjSeguradora,
    string? NumeroExtrato,
    DateTime? DataExtrato,
    DateTime? PeriodoDe,
    DateTime? PeriodoAte,
    decimal? TotalComissaoImpresso,
    IReadOnlyList<LinhaExtratoLida> Linhas,
    IReadOnlyList<string> Avisos,
    string Modelo = "",
    int TokensEntrada = 0,
    int TokensSaida = 0);

/// <summary>Lê um extrato de comissão em PDF. A implementação real chama o Claude; os testes usam uma falsa.</summary>
public interface IExtratorExtrato
{
    Task<ExtratoLido> LerAsync(byte[] pdf, CancellationToken ct = default);
}

/// <summary>Leitura do extrato pela API do Claude, com saída estruturada (JSON Schema).</summary>
public class ExtratorExtratoClaude(NfseOptions options) : IExtratorExtrato
{
    /// <summary>Limite da requisição é 32 MB; o PDF vai em base64 (+33%).</summary>
    public const int TamanhoMaximoPdf = 20 * 1024 * 1024;

    public const string Instrucoes = """
        Você lê extratos de comissão que seguradoras brasileiras enviam a corretoras de seguros.
        Extraia do PDF anexado os dados do extrato e todas as linhas de comissão, sem pular nenhuma página.

        Regras:
        - Uma linha por lançamento de comissão (apólice/endosso/parcela). Não some nem agrupe lançamentos.
        - valor_comissao é a comissão BRUTA da linha (antes de IR, ISS ou outras retenções).
          Estornos e cancelamentos entram com valor negativo.
        - Valores em reais como número, com ponto decimal (1.234,56 vira 1234.56). Percentuais como número (25% vira 25).
        - total_comissao_impresso é o total de comissão bruta impresso no extrato; null se o extrato não imprime.
          Não calcule esse total: copie o que está impresso.
        - Datas no formato AAAA-MM-DD; null quando não houver.
        - documento: CPF ou CNPJ do segurado só com dígitos, se aparecer; senão null.
        - Campos que não existem no extrato ficam null. Não invente valores.
        - Em avisos, liste em português o que impediu uma leitura segura (página ilegível, linha cortada,
          total que não fecha, valores líquidos sem a comissão bruta). Lista vazia se não houver.
        """;

    public static readonly string EsquemaJson = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["seguradora", "cnpj_seguradora", "numero_extrato", "data_extrato", "periodo_de", "periodo_ate",
                       "total_comissao_impresso", "linhas", "avisos"],
          "properties": {
            "seguradora": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
            "cnpj_seguradora": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
            "numero_extrato": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
            "data_extrato": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
            "periodo_de": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
            "periodo_ate": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
            "total_comissao_impresso": { "anyOf": [{ "type": "number" }, { "type": "null" }] },
            "avisos": { "type": "array", "items": { "type": "string" } },
            "linhas": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["segurado", "documento", "apolice", "endosso", "proposta", "parcela", "ramo",
                             "premio", "percentual_comissao", "valor_comissao"],
                "properties": {
                  "segurado": { "type": "string" },
                  "documento": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
                  "apolice": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
                  "endosso": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
                  "proposta": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
                  "parcela": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
                  "ramo": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
                  "premio": { "anyOf": [{ "type": "number" }, { "type": "null" }] },
                  "percentual_comissao": { "anyOf": [{ "type": "number" }, { "type": "null" }] },
                  "valor_comissao": { "type": "number" }
                }
              }
            }
          }
        }
        """;

    public async Task<ExtratoLido> LerAsync(byte[] pdf, CancellationToken ct = default)
    {
        if (pdf.Length == 0 || !pdf.AsSpan(0, Math.Min(5, pdf.Length)).SequenceEqual("%PDF-"u8))
            throw new InvalidOperationException("O arquivo não é um PDF.");
        if (pdf.Length > TamanhoMaximoPdf)
            throw new InvalidOperationException($"PDF muito grande ({pdf.Length / 1024 / 1024} MB). O limite é {TamanhoMaximoPdf / 1024 / 1024} MB.");

        var client = string.IsNullOrWhiteSpace(options.ChaveApiClaude)
            ? new AnthropicClient()
            : new AnthropicClient { ApiKey = options.ChaveApiClaude };

        var esquema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(EsquemaJson)!;
        var parametros = new MessageCreateParams
        {
            Model = options.ModeloExtrato,
            MaxTokens = 64000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            System = new List<BetaTextBlockParam> { new() { Text = Instrucoes } },
            OutputConfig = new BetaOutputConfig { Format = new BetaJsonOutputFormat { Schema = esquema } },
            Messages =
            [
                new BetaUserMessageParam
                {
                    Content = new List<BetaContentBlockParam>
                    {
                        new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = Convert.ToBase64String(pdf) } },
                        new BetaTextBlockParam { Text = "Extraia o extrato de comissão deste PDF." },
                    },
                },
            ],
        };

        var texto = new StringBuilder();
        bool recusada = false, cortada = false;
        string? modelo = null;
        long entrada = 0, saida = 0;
        try
        {
            await foreach (var evento in client.Beta.Messages.CreateStreaming(parametros, ct))
            {
                if (evento.TryPickStart(out var inicio))
                {
                    modelo = inicio.Message.Model;
                    entrada = inicio.Message.Usage.InputTokens;
                }
                else if (evento.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var t))
                {
                    texto.Append(t.Text);
                }
                else if (evento.TryPickDelta(out var fim))
                {
                    recusada |= fim.Delta.StopReason == BetaStopReason.Refusal;
                    cortada |= fim.Delta.StopReason == BetaStopReason.MaxTokens;
                    saida = fim.Usage.OutputTokens;
                }
            }
        }
        catch (AnthropicUnauthorizedException)
        {
            throw new InvalidOperationException(
                "A chave da API do Claude foi recusada. Confira Nfse:ChaveApiClaude no appsettings desta estação.");
        }
        catch (AnthropicRateLimitException)
        {
            throw new InvalidOperationException("Limite de uso da API do Claude atingido. Tente de novo em alguns minutos.");
        }
        catch (AnthropicIOException ex)
        {
            throw new InvalidOperationException($"Sem conexão com a API do Claude: {ex.Message}");
        }

        if (recusada)
            throw new InvalidOperationException("A leitura foi recusada pelo modelo. Confira se o arquivo é mesmo um extrato de comissão.");
        if (cortada)
            throw new InvalidOperationException("O extrato é grande demais para uma leitura só. Divida o PDF em partes e importe cada uma.");

        return Interpretar(texto.ToString()) with
        {
            Modelo = modelo ?? options.ModeloExtrato,
            TokensEntrada = (int)entrada,
            TokensSaida = (int)saida,
        };
    }

    /// <summary>Converte o JSON da resposta (no formato do <see cref="EsquemaJson"/>) em <see cref="ExtratoLido"/>.</summary>
    public static ExtratoLido Interpretar(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { throw new InvalidOperationException("A resposta da leitura veio incompleta. Tente de novo."); }

        using (doc)
        {
            var r = doc.RootElement;
            var linhas = new List<LinhaExtratoLida>();
            if (r.TryGetProperty("linhas", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var l in arr.EnumerateArray())
                {
                    var valor = Numero(l, "valor_comissao");
                    if (valor is null) continue;
                    linhas.Add(new LinhaExtratoLida(
                        Texto(l, "segurado") ?? "",
                        Digitos(Texto(l, "documento")),
                        Texto(l, "apolice"), Texto(l, "endosso"), Texto(l, "proposta"),
                        Texto(l, "parcela"), Texto(l, "ramo"),
                        Numero(l, "premio"), Numero(l, "percentual_comissao"),
                        decimal.Round(valor.Value, 2)));
                }

            var avisos = new List<string>();
            if (r.TryGetProperty("avisos", out var av) && av.ValueKind == JsonValueKind.Array)
                avisos.AddRange(av.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String)
                    .Select(a => a.GetString()!).Where(a => a.Length > 0));

            return new ExtratoLido(
                Texto(r, "seguradora"), Digitos(Texto(r, "cnpj_seguradora")), Texto(r, "numero_extrato"),
                Data(r, "data_extrato"), Data(r, "periodo_de"), Data(r, "periodo_ate"),
                Numero(r, "total_comissao_impresso") is { } total ? decimal.Round(total, 2) : null,
                linhas, avisos);
        }
    }

    private static string? Texto(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static decimal? Numero(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;

    private static DateTime? Data(JsonElement e, string nome) =>
        Texto(e, nome) is { } s && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;

    private static string? Digitos(string? s)
    {
        if (s is null) return null;
        var d = new string(s.Where(char.IsDigit).ToArray());
        return d.Length is 11 or 14 ? d : null;
    }
}
