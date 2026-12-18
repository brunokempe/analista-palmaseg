using System.Globalization;
using System.Text;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Mensagem de rejeição pronta para a tela: o texto original e, quando possível, o que fazer.</summary>
public record ExplicacaoRejeicao(string Mensagem, string? Dica);

/// <summary>
/// Traduz rejeições (da Sefin, do XSD ou das regras locais) em uma dica de correção.
/// Reconhece por palavra-chave na mensagem, não por uma tabela de códigos: a mensagem da Sefin
/// sempre vem junto e é mostrada na íntegra; a dica só ajuda a achar o campo.
/// </summary>
public static class MensagensSefin
{
    private static readonly (string[] Termos, string Dica)[] Regras =
    [
        (["xmotivo"], "Descreva o motivo (mínimo de 15 caracteres) e reenvie."),
        (["certificado", "assinatura"], "Confira o certificado A1 do emissor em Configuração (validade e CNPJ)."),
        (["cpf", "cnpj", "tomador"], "Confira o CPF/CNPJ e o nome do tomador no cadastro de tomadores."),
        (["municipio", "ibge", "clocemi", "cloc"], "Confira o código IBGE do município (emissor e endereço do tomador)."),
        (["aliquota", "paliq"], "Confira a alíquota do mês em Configuração e a opção de ISS retido."),
        (["ctribnac", "codigo de tributacao", "item da lista", "nbs"], "Confira o código de tributação nacional do serviço."),
        (["competencia", "dcompet"], "A competência não pode ser futura nem muito antiga; ajuste a data."),
        (["simples", "regime", "opsimpnac", "regaptribsn"], "Confira a opção pelo Simples Nacional do emissor em Configuração."),
        (["inscricao municipal"], "Confira a inscrição municipal do emissor em Configuração."),
        (["ja existe", "duplicad", "ja foi"], "Já há uma DPS com esse número: consulte a nota na Sefin antes de reenviar."),
        (["valor", "vserv", "desconto"], "Confira valor do serviço e desconto (o desconto não pode ser maior que o valor)."),
        (["cep", "endereco", "logradouro"], "Complete ou apague o endereço do tomador (ele só vai na nota se estiver completo)."),
    ];

    public static ExplicacaoRejeicao Explicar(string? codigo, string? mensagem)
    {
        var texto = string.IsNullOrWhiteSpace(mensagem) ? "Rejeitada sem mensagem." : mensagem.Trim();
        var prefixo = codigo switch
        {
            null or "" => "",
            "LOCAL" => "Conferência do gestor: ",
            "XSD" => "Leiaute (XSD): ",
            _ when texto.StartsWith(codigo, StringComparison.OrdinalIgnoreCase) => "",
            _ => $"{codigo} · ",
        };

        var normal = SemAcento(texto).ToLowerInvariant();
        string? dica = null;
        foreach (var (termos, d) in Regras)
            if (termos.Any(normal.Contains)) { dica = d; break; }

        if (dica is null && codigo == "XSD")
            dica = "Algum campo está fora do formato; o nome do campo aparece na mensagem.";

        return new ExplicacaoRejeicao(prefixo + texto, dica);
    }

    private static string SemAcento(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}
