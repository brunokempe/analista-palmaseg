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

/// <summary>Lê um extrato de comissão em PDF. A implementação real é o <see cref="ExtratorExtratoLocal"/> (sem IA); os testes usam uma falsa.</summary>
public interface IExtratorExtrato
{
    Task<ExtratoLido> LerAsync(byte[] pdf, CancellationToken ct = default);
}
