using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AnalistaPalmaseg.Core.Services.Nfse;

public record TransacaoOfx(string FitId, DateTime Data, decimal Valor, string? Tipo, string Descricao, string? Documento);

public record ExtratoOfx(string? Banco, string? Conta, DateTime? De, DateTime? Ate, IReadOnlyList<TransacaoOfx> Transacoes);

/// <summary>
/// Lê extratos OFX dos bancos brasileiros: OFX 1.x (SGML, tags sem fechamento, geralmente Windows-1252)
/// e OFX 2.x (XML). Só o que a conciliação precisa: conta, período e lançamentos.
/// </summary>
public static partial class LeitorOfx
{
    static LeitorOfx() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ExtratoOfx Ler(byte[] dados)
    {
        var texto = Decodificar(dados);
        if (!texto.Contains("<OFX>", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("O arquivo não parece um extrato OFX (falta a marca <OFX>).");

        var transacoes = new List<TransacaoOfx>();
        foreach (Match bloco in BlocoTransacao().Matches(texto))
        {
            var t = bloco.Groups[1].Value;
            var valorTexto = Campo(t, "TRNAMT");
            var dataTexto = Campo(t, "DTPOSTED");
            if (valorTexto is null || dataTexto is null || Data(dataTexto) is not { } data) continue;
            var nome = Campo(t, "NAME");
            var memo = Campo(t, "MEMO");
            var descricao = string.Join(" - ", new[] { nome, memo }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
            var fitId = Campo(t, "FITID");
            var valor = Valor(valorTexto);
            var documento = Campo(t, "CHECKNUM") ?? Campo(t, "REFNUM");
            // Sem FITID (raro): monta um id estável com data, valor e descrição.
            fitId ??= $"{data:yyyyMMdd}|{valor.ToString(CultureInfo.InvariantCulture)}|{descricao}".GetHashCode().ToString("x8");
            transacoes.Add(new TransacaoOfx(fitId.Trim(), data, valor, Campo(t, "TRNTYPE"), descricao.Trim(), documento?.Trim()));
        }

        return new ExtratoOfx(Campo(texto, "BANKID"), Campo(texto, "ACCTID"),
            Campo(texto, "DTSTART") is { } de ? Data(de) : null,
            Campo(texto, "DTEND") is { } ate ? Data(ate) : null, transacoes);
    }

    /// <summary>UTF-8 se for válido (OFX 2.x e alguns bancos); senão Windows-1252 (OFX 1.x "CHARSET:1252").</summary>
    private static string Decodificar(byte[] dados)
    {
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(dados).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1252).GetString(dados); }
    }

    private static string? Campo(string bloco, string tag)
    {
        var m = Regex.Match(bloco, $@"<{tag}>\s*([^<\r\n]*)", RegexOptions.IgnoreCase);
        var v = m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
        return string.IsNullOrEmpty(v) ? null : v;
    }

    /// <summary>"20261210", "20261210120000", "20261210120000[-3:BRT]".</summary>
    internal static DateTime? Data(string texto)
    {
        var d = new string(texto.TakeWhile(char.IsDigit).ToArray());
        return d.Length >= 8 && DateTime.TryParseExact(d[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var r)
            ? r : null;
    }

    /// <summary>Aceita "1234.56", "-1234.56", "1234,56" e "1.234,56" (alguns bancos fogem do padrão).</summary>
    internal static decimal Valor(string texto)
    {
        var t = texto.Trim().Replace(" ", "");
        if (t.Contains(',') && t.Contains('.'))
            t = t.LastIndexOf(',') > t.LastIndexOf('.') ? t.Replace(".", "").Replace(',', '.') : t.Replace(",", "");
        else if (t.Contains(','))
            t = t.Replace(',', '.');
        return decimal.Parse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"<STMTTRN>(.*?)</STMTTRN>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BlocoTransacao();
}
