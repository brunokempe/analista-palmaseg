using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>
/// Mensagem de rejeição pronta para a tela: o texto original e, quando possível, o que fazer.
/// <see cref="Conhecida"/> é a entrada da base de conhecimento, quando o código já foi resolvido antes.
/// </summary>
public record ExplicacaoRejeicao(string Mensagem, string? Dica, RejeicaoConhecida? Conhecida = null);

/// <summary>Uma rejeição já estudada: causa, correção e os casos em que apareceu.</summary>
public record RejeicaoConhecida(string Codigo, string Titulo, string Causa, string ComoCorrigir, string? Onde,
    IReadOnlyList<CasoRejeicao> Casos);

public record CasoRejeicao(string Data, string? Ambiente, string Contexto, string Solucao);

/// <summary>
/// Traduz rejeições (da Sefin, do XSD ou das regras locais) em uma dica de correção.
/// Primeiro procura o código na base de conhecimento (BaseRejeicoes.json, ver docs/NFSE_REJEICOES.md);
/// sem entrada, cai nas palavras-chave da mensagem. A mensagem da Sefin é sempre mostrada na íntegra.
/// </summary>
public static class MensagensSefin
{
    private static readonly Lazy<IReadOnlyDictionary<string, RejeicaoConhecida>> _base = new(CarregarBase);

    /// <summary>Todas as rejeições da base, por código.</summary>
    public static IReadOnlyDictionary<string, RejeicaoConhecida> Base => _base.Value;

    private static IReadOnlyDictionary<string, RejeicaoConhecida> CarregarBase()
    {
        using var s = typeof(MensagensSefin).Assembly.GetManifestResourceStream("BaseRejeicoes.json")
            ?? throw new InvalidOperationException("BaseRejeicoes.json não embutido no assembly.");
        using var doc = JsonDocument.Parse(s);
        var opcoes = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var lista = doc.RootElement.GetProperty("rejeicoes").Deserialize<List<RejeicaoConhecida>>(opcoes) ?? [];
        return lista.ToDictionary(r => r.Codigo.Trim().ToUpperInvariant());
    }

    /// <summary>Código da Sefin no começo da mensagem ("E0120 - ..."), quando o código não veio separado.</summary>
    private static readonly Regex CodigoNaMensagem = new(@"^\s*(E\d{4})\b", RegexOptions.IgnoreCase);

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

        var chave = (codigo is { Length: > 0 } && codigo is not ("LOCAL" or "XSD") ? codigo
            : CodigoNaMensagem.Match(texto) is { Success: true } m ? m.Groups[1].Value : null)?.Trim().ToUpperInvariant();
        if (chave is not null && Base.TryGetValue(chave, out var conhecida))
            return new ExplicacaoRejeicao(prefixo + texto,
                $"{conhecida.Titulo}. {conhecida.ComoCorrigir}" + (conhecida.Onde is null ? "" : $" (Onde: {conhecida.Onde}.)"),
                conhecida);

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
