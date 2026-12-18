namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Regras e constantes do emissor de NFS-e.</summary>
public static class NfseRegras
{
    /// <summary>Máximo de CNPJs emissores ativos por conta (plano).</summary>
    public const int LimiteEmissores = 5;

    /// <summary>Dias antes do vencimento do certificado para começar a avisar.</summary>
    public const int DiasAvisoVencimentoCertificado = 30;

    /// <summary>Tentativas de transmissão antes de marcar a nota como Erro.</summary>
    public const int MaxTentativas = 5;

    /// <summary>Tempo após o qual uma nota parada em "Transmitindo" é reconsultada/reenfileirada.</summary>
    public static readonly TimeSpan TimeoutTransmissao = TimeSpan.FromMinutes(5);

    public static TimeSpan Backoff(int tentativa) =>
        TimeSpan.FromSeconds(Math.Min(15 * Math.Pow(2, Math.Max(0, tentativa - 1)), 15 * 60));

    public static decimal Arredondar(decimal valor) => Math.Round(valor, 2, MidpointRounding.AwayFromZero);

    /// <summary>Base de cálculo = valor do serviço − desconto incondicionado.</summary>
    public static decimal BaseCalculo(decimal valorServico, decimal desconto) =>
        Math.Max(0, valorServico - desconto);

    public static decimal ValorIss(decimal valorServico, decimal desconto, decimal aliquotaIssPercentual) =>
        Arredondar(BaseCalculo(valorServico, desconto) * aliquotaIssPercentual / 100m);

    public static decimal TributosEstimados(decimal valorServico, decimal desconto, decimal aliquotaPercentual) =>
        Arredondar(BaseCalculo(valorServico, desconto) * aliquotaPercentual / 100m);

    /// <summary>Valor líquido = valor − desconto incondicionado − ISS (se retido pelo tomador).</summary>
    public static decimal ValorLiquido(decimal valorServico, decimal desconto, decimal valorIss, bool issRetido) =>
        Arredondar(valorServico - desconto - (issRetido ? valorIss : 0m));
}
