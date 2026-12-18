using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class MensagensSefinTests
{
    [Fact]
    public void Reconhece_campo_e_mantem_mensagem_original()
    {
        var e = MensagensSefin.Explicar("E0078", "Quando o campo cMotivo = 99, o campo xMotivo deve ser informado.");
        Assert.StartsWith("E0078 · Quando", e.Mensagem);
        Assert.Contains("15 caracteres", e.Dica);
    }

    [Fact]
    public void Nao_repete_codigo_que_ja_esta_na_mensagem()
    {
        var e = MensagensSefin.Explicar("E0078", "E0078: xMotivo obrigatório");
        Assert.Equal("E0078: xMotivo obrigatório", e.Mensagem);
    }

    [Theory]
    [InlineData("LOCAL", "CNPJ do tomador inválido", "Conferência do gestor: ", "tomador")]
    [InlineData("E9999", "Município de incidência não confere", "E9999 · ", "IBGE")]
    [InlineData("XSD", "O elemento 'vServ' é inválido", "Leiaute (XSD): ", "valor")]
    public void Prefixo_e_dica(string codigo, string msg, string prefixo, string trechoDica)
    {
        var e = MensagensSefin.Explicar(codigo, msg);
        Assert.StartsWith(prefixo, e.Mensagem);
        Assert.Contains(trechoDica, e.Dica, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sem_regra_fica_sem_dica()
    {
        Assert.Null(MensagensSefin.Explicar("E1234", "Erro interno do servidor da Sefin").Dica);
    }

    [Fact]
    public void Base_de_rejeicoes_e_valida()
    {
        var b = MensagensSefin.Base;
        Assert.NotEmpty(b);
        foreach (var (codigo, r) in b)
        {
            Assert.Matches(@"^E\d{4}$", codigo);
            Assert.False(string.IsNullOrWhiteSpace(r.Titulo), codigo);
            Assert.False(string.IsNullOrWhiteSpace(r.Causa), codigo);
            Assert.False(string.IsNullOrWhiteSpace(r.ComoCorrigir), codigo);
            foreach (var c in r.Casos)
            {
                Assert.True(DateTime.TryParseExact(c.Data, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _), $"{codigo}: data {c.Data}");
                Assert.False(string.IsNullOrWhiteSpace(c.Solucao), codigo);
            }
        }
    }

    [Fact]
    public void Codigo_da_base_tem_prioridade_sobre_palavra_chave()
    {
        // A mensagem fala de "tomador", mas a orientação certa é a de retenção (E0657).
        var e = MensagensSefin.Explicar("E0657",
            "A informação de retenção do ISSQN (tpRetISSQN) informada na DPS está em desacordo com as regras vigentes de retenção aplicáveis ao tomador.");
        Assert.NotNull(e.Conhecida);
        Assert.Contains("ISS retido", e.Dica);
        Assert.NotEmpty(e.Conhecida!.Casos);
    }

    [Fact]
    public void Acha_o_codigo_no_comeco_da_mensagem()
    {
        var e = MensagensSefin.Explicar(null, "E0120 - IM do prestador não deve ser informado");
        Assert.Equal("E0120", e.Conhecida?.Codigo);
    }
}
