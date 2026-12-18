using System.Text.Json;
using AnalistaPalmaseg.Core.Services.Nfse;
using Anthropic.Models.Beta.Messages;

namespace AnalistaPalmaseg.Core.Tests;

/// <summary>Modelo falso: devolve respostas prontas, em ordem, e guarda o que recebeu.</summary>
internal sealed class ClienteAssistenteRoteiro(params string[] respostasJson) : IClienteAssistenteNfse
{
    private int _i;
    public List<MessageCreateParams> Recebidos { get; } = [];

    public Task<BetaMessage> EnviarAsync(MessageCreateParams parametros, CancellationToken ct)
    {
        Recebidos.Add(parametros);
        if (_i >= respostasJson.Length) throw new InvalidOperationException("Roteiro acabou.");
        return Task.FromResult(JsonSerializer.Deserialize<BetaMessage>(respostasJson[_i++])!);
    }

    public static string Ferramenta(string id, string nome, object entrada) => Mensagem("tool_use",
        $$"""[{"type":"thinking","thinking":"","signature":"sig-{{id}}"},{"type":"tool_use","id":"{{id}}","name":"{{nome}}","input":{{JsonSerializer.Serialize(entrada)}}}]""");

    public static string Texto(string texto) => Mensagem("end_turn", $$"""[{"type":"text","text":{{JsonSerializer.Serialize(texto)}}}]""");

    public static string Mensagem(string parada, string conteudo) =>
        $$"""{"id":"msg","type":"message","role":"assistant","model":"claude-opus-5-5","stop_reason":"{{parada}}","stop_sequence":null,"usage":{"input_tokens":100,"output_tokens":20},"content":{{conteudo}}}""";
}

public class AssistenteNfseTests
{
    [Fact]
    public void Bloco_da_resposta_volta_identico_no_historico()
    {
        var msg = JsonSerializer.Deserialize<BetaMessage>(ClienteAssistenteRoteiro.Ferramenta("t1", "buscar_notas", new { texto = "fulano" }))!;
        foreach (var b in msg.Content)
            Assert.Equal(JsonSerializer.Serialize(b), JsonSerializer.Serialize(ConversaAssistenteNfse.ParaParametro(b)));
    }

    [Fact]
    public void Ferramentas_tem_esquema_valido()
    {
        Assert.Equal(5, FerramentasAssistenteNfse.Definicoes.Count);
        foreach (var t in FerramentasAssistenteNfse.Definicoes)
        {
            Assert.Matches("^[a-z_]+$", t.Name);
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            Assert.Contains("\"type\":\"object\"", JsonSerializer.Serialize(t.InputSchema));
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
}
