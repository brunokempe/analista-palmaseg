namespace AnalistaPalmaseg.Core.Models;

/// <summary>Serviço prestado pelo emissor (ex.: corretagem de seguros, aluguel).</summary>
public class ServicoNfse
{
    public int Id { get; set; }
    public int EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    public string Nome { get; set; } = string.Empty;

    /// <summary>cTribNac — código de tributação nacional (6 dígitos, ex.: 100102 = corretagem de seguros).</summary>
    public string CodigoTributacaoNacional { get; set; } = string.Empty;

    /// <summary>cTribMun — código de tributação municipal (opcional, 3 dígitos).</summary>
    public string? CodigoTributacaoMunicipal { get; set; }

    /// <summary>cNBS — Nomenclatura Brasileira de Serviços (opcional, 9 dígitos).</summary>
    public string? CodigoNbs { get; set; }

    /// <summary>Texto padrão da descrição do serviço (xDescServ), editável na nota.</summary>
    public string DescricaoPadrao { get; set; } = string.Empty;

    /// <summary>ISS retido pelo tomador por padrão.</summary>
    public bool IssRetidoPadrao { get; set; }

    public bool Ativo { get; set; } = true;
}
