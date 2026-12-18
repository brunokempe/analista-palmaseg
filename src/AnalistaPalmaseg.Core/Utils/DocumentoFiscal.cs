namespace AnalistaPalmaseg.Core.Utils;

/// <summary>Validação e formatação de CPF/CNPJ (só dígitos na entrada).</summary>
public static class DocumentoFiscal
{
    public static string SomenteDigitos(string? valor) =>
        valor is null ? string.Empty : new string(valor.Where(char.IsDigit).ToArray());

    public static bool CpfValido(string? cpf)
    {
        var d = SomenteDigitos(cpf);
        if (d.Length != 11 || d.Distinct().Count() == 1) return false;
        return DigitoCpf(d[..9]) == d[9] - '0' && DigitoCpf(d[..10]) == d[10] - '0';
    }

    public static bool CnpjValido(string? cnpj)
    {
        var d = SomenteDigitos(cnpj);
        if (d.Length != 14 || d.Distinct().Count() == 1) return false;
        int[] p1 = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        int[] p2 = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        return DigitoCnpj(d[..12], p1) == d[12] - '0' && DigitoCnpj(d[..13], p2) == d[13] - '0';
    }

    public static string Formatar(string? documento)
    {
        var d = SomenteDigitos(documento);
        return d.Length switch
        {
            11 => $"{d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}",
            14 => $"{d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}",
            _ => documento ?? string.Empty,
        };
    }

    private static int DigitoCpf(string baseDigitos)
    {
        var peso = baseDigitos.Length + 1;
        var soma = baseDigitos.Sum(c => (c - '0') * peso--);
        var resto = soma % 11;
        return resto < 2 ? 0 : 11 - resto;
    }

    private static int DigitoCnpj(string baseDigitos, int[] pesos)
    {
        var soma = baseDigitos.Select((c, i) => (c - '0') * pesos[i]).Sum();
        var resto = soma % 11;
        return resto < 2 ? 0 : 11 - resto;
    }
}
