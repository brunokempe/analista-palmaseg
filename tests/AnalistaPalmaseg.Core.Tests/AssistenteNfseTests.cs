using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

/// <summary>Modelo falso: devolve respostas prontas (formato de chat do OpenRouter), em ordem, e guarda o que recebeu.</summary>
public sealed class ClienteAssistenteRoteiro(params string[] respostasJson) : IClienteAssistenteNfse
{
    private int _i;
    public List<JsonObject> Recebidos { get; } = [];

    public Task<JsonObject> EnviarAsync(JsonObject corpo, CancellationToken ct)
    {
        Recebidos.Add((JsonObject)corpo.DeepClone());
        if (_i >= respostasJson.Length) throw new InvalidOperationException("Roteiro acabou.");
        return Task.FromResult(JsonNode.Parse(respostasJson[_i++])!.AsObject());
    }

    public static string Ferramenta(string id, string nome, object entrada) => Mensagem("tool_calls", new JsonObject
    {
        ["role"] = "assistant",
        ["content"] = null,
        ["reasoning"] = "pensando em " + id,
        ["tool_calls"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = id, ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = nome, ["arguments"] = JsonSerializer.Serialize(entrada) },
            },
        },
    });

    public static string Texto(string texto) => Mensagem("stop", new JsonObject { ["role"] = "assistant", ["content"] = texto });

    private static string Mensagem(string motivo, JsonObject mensagem) => new JsonObject
    {
        ["id"] = "gen-1", ["model"] = "z-ai/glm-5.3:free", ["object"] = "chat.completion",
        ["choices"] = new JsonArray { new JsonObject { ["index"] = 0, ["finish_reason"] = motivo, ["message"] = mensagem } },
        ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 20, ["total_tokens"] = 120 },
    }.ToJsonString();
}

public class AssistenteNfseTests
{
    [Fact]
    public void Argumentos_vem_como_texto_json()
    {
        var chamada = new JsonObject { ["function"] = new JsonObject { ["name"] = "buscar_notas", ["arguments"] = "{\"texto\":\"fulano\"}" } };
        Assert.Equal("fulano", ConversaAssistenteNfse.Argumentos(chamada).GetProperty("texto").GetString());
        chamada["function"]!["arguments"] = "";
        Assert.Equal(JsonValueKind.Object, ConversaAssistenteNfse.Argumentos(chamada).ValueKind);
        chamada["function"]!["arguments"] = "{quebrado";
        Assert.Throws<InvalidOperationException>(() => ConversaAssistenteNfse.Argumentos(chamada));
    }

    [Fact]
    public void Ferramentas_tem_esquema_valido()
    {
        Assert.Equal(5, FerramentasAssistenteNfse.Definicoes.Count);
        foreach (var t in FerramentasAssistenteNfse.Definicoes)
        {
            Assert.Matches("^[a-z_]+$", t.Nome);
            Assert.False(string.IsNullOrWhiteSpace(t.Descricao));
            var req = t.ParaRequisicao();
            Assert.Equal("function", req["type"]!.GetValue<string>());
            Assert.Equal("object", req["function"]!["parameters"]!["type"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("2026-11", 2026, 11)]
    [InlineData("2026-11-15", 2026, 11)]
    public void Competencia_aceita_AAAA_MM(string texto, int ano, int mes)
    {
        var e = JsonSerializer.SerializeToElement(new { c = texto });
        Assert.Equal(new DateTime(ano, mes, 1), FerramentasAssistenteNfse.Competencia(e, "c"));
        Assert.Null(FerramentasAssistenteNfse.Competencia(JsonSerializer.SerializeToElement(new { c = "11/2026" }), "c"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, null, "recusada")]
    [InlineData(HttpStatusCode.TooManyRequests, null, "Limite de uso")]
    [InlineData(HttpStatusCode.OK, "rate_limit_exceeded", "Limite de uso")]
    [InlineData(HttpStatusCode.PaymentRequired, null, "sem créditos")]
    [InlineData(HttpStatusCode.NotFound, null, "settings/privacy")]
    public void Erros_do_openrouter_viram_mensagem_clara(HttpStatusCode status, string? tipo, string trecho)
    {
        var erro = tipo is null ? null : new JsonObject { ["code"] = 429, ["message"] = "x", ["metadata"] = new JsonObject { ["error_type"] = tipo } };
        Assert.Contains(trecho, OpenRouterCliente.Mensagem(status, erro, null));
    }
}
