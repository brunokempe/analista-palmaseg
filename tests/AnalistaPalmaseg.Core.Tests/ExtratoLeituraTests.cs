using System.Text.Json;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class ExtratoLeituraTests
{
    [Fact]
    public void Interpreta_resposta_estruturada()
    {
        var json = """
            {"seguradora":"PORTO SEGURO CIA DE SEGUROS GERAIS","cnpj_seguradora":"61.198.164/0001-60",
             "numero_extrato":"000123","data_extrato":"2026-12-05","periodo_de":"2026-11-01","periodo_ate":"2026-11-30",
             "total_comissao_impresso":1234.5,
             "avisos":["Página 3 com baixa resolução",""],
             "linhas":[
               {"segurado":" FULANO DE TESTE ","documento":"529.982.247-25","apolice":"0531.12.345678","endosso":"0",
                "proposta":null,"parcela":"1/10","ramo":"Auto","premio":2000,"percentual_comissao":20,"valor_comissao":400.004},
               {"segurado":"ESTORNO","documento":"123","apolice":null,"endosso":null,"proposta":null,"parcela":null,
                "ramo":null,"premio":null,"percentual_comissao":null,"valor_comissao":-15.5},
               {"segurado":"SEM VALOR","documento":null,"apolice":null,"endosso":null,"proposta":null,"parcela":null,
                "ramo":null,"premio":null,"percentual_comissao":null,"valor_comissao":null}
             ]}
            """;
        var e = ExtratorExtratoOpenRouter.Interpretar(json);

        Assert.Equal("61198164000160", e.CnpjSeguradora);
        Assert.Equal("000123", e.NumeroExtrato);
        Assert.Equal(new DateTime(2026, 11, 30), e.PeriodoAte);
        Assert.Equal(1234.50m, e.TotalComissaoImpresso);
        Assert.Equal(["Página 3 com baixa resolução"], e.Avisos);
        Assert.Equal(2, e.Linhas.Count); // linha sem valor é ignorada
        var l = e.Linhas[0];
        Assert.Equal("FULANO DE TESTE", l.Segurado);
        Assert.Equal("52998224725", l.Documento);
        Assert.Equal(400.00m, l.ValorComissao);
        Assert.Null(e.Linhas[1].Documento); // "123" não é CPF/CNPJ
        Assert.Equal(-15.50m, e.Linhas[1].ValorComissao);
    }

    [Fact]
    public void Resposta_cortada_vira_mensagem_clara()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ExtratorExtratoOpenRouter.Interpretar("{\"linhas\":[{\"seg"));
        Assert.Contains("incompleta", ex.Message);
    }

    [Fact]
    public void Esquema_exige_todos_os_campos()
    {
        // Saída estruturada: todo objeto precisa de additionalProperties=false e de todas as propriedades em required.
        using var doc = JsonDocument.Parse(ExtratorExtratoOpenRouter.EsquemaJson);
        void Conferir(JsonElement obj)
        {
            Assert.False(obj.GetProperty("additionalProperties").GetBoolean());
            var props = obj.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToList();
            var req = obj.GetProperty("required").EnumerateArray().Select(r => r.GetString()!).Order().ToList();
            Assert.Equal(props, req);
        }
        Conferir(doc.RootElement);
        Conferir(doc.RootElement.GetProperty("properties").GetProperty("linhas").GetProperty("items"));
    }

    [Fact]
    public void Tira_cerca_de_codigo_em_volta_do_json()
    {
        var e = ExtratorExtratoOpenRouter.Interpretar("Aqui está:\n```json\n{\"seguradora\":\"X\",\"linhas\":[],\"avisos\":[]}\n```");
        Assert.Equal("X", e.Seguradora);
    }

    [Fact]
    public async Task Sem_chave_do_openrouter_explica_o_que_configurar()
    {
        var anterior = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
        Environment.SetEnvironmentVariable("OPENROUTER_API_KEY", null);
        try
        {
            var extrator = new ExtratorExtratoOpenRouter(new NfseOptions());
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => extrator.LerAsync("%PDF-1.4 teste"u8.ToArray()));
            Assert.Contains("ChaveApiOpenRouter", ex.Message);
        }
        finally { Environment.SetEnvironmentVariable("OPENROUTER_API_KEY", anterior); }
    }

    [Fact]
    public async Task Recusa_arquivo_que_nao_e_pdf_sem_chamar_a_api()
    {
        var extrator = new ExtratorExtratoOpenRouter(new NfseOptions());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => extrator.LerAsync("nao sou pdf"u8.ToArray()));
        Assert.Contains("PDF", ex.Message);
    }

    [Theory]
    [InlineData("Porto Seguro Cia. de Seguros Gerais", "PORTO")]
    [InlineData("ALLIANZ SEGUROS S.A.", "ALLIANZ")]
    [InlineData("Zurich Minas Brasil Seguros S/A", "ZURICH MINAS BRASIL")]
    [InlineData("  José da Silva ", "JOSE SILVA")]
    public void Normaliza_nomes(string nome, string esperado) =>
        Assert.Equal(esperado, ImportacaoExtratoService.NomeNormalizado(nome));
}
