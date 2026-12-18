namespace AnalistaPalmaseg.Core.Models;

public enum StatusImportacaoExtrato { EmRevisao = 1, Emitida = 2, Descartada = 3 }

/// <summary>Como as linhas do extrato viram notas.</summary>
public enum ModoEmissaoExtrato
{
    /// <summary>Uma nota para a seguradora (PJ) com a soma das linhas selecionadas.</summary>
    AgrupadaNaSeguradora = 1,
    /// <summary>Uma nota por linha, tendo o segurado como tomador.</summary>
    UmaPorSegurado = 2,
}

/// <summary>Extrato de comissão (PDF) lido pelo leitor local, à espera de revisão e emissão.</summary>
public class ImportacaoExtrato
{
    public int Id { get; set; }
    public int EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    // Seguradora: o que foi lido e o cadastro a que foi ligada
    public int? SeguradoraId { get; set; }
    public Seguradora? Seguradora { get; set; }
    public string? SeguradoraLida { get; set; }
    public string? CnpjSeguradoraLido { get; set; }

    public string? NumeroExtrato { get; set; }
    public DateTime? DataExtrato { get; set; }
    public DateTime? PeriodoDe { get; set; }
    public DateTime? PeriodoAte { get; set; }

    // Arquivo (o hash bloqueia importar o mesmo PDF duas vezes)
    public string NomeArquivo { get; set; } = string.Empty;
    public string HashArquivo { get; set; } = string.Empty;
    public byte[]? ArquivoPdf { get; set; }

    // Conferência: total impresso no extrato x soma das linhas lidas
    public decimal? TotalImpresso { get; set; }
    public decimal TotalLido { get; set; }

    // Emissão
    public DateTime Competencia { get; set; }
    public ModoEmissaoExtrato Modo { get; set; } = ModoEmissaoExtrato.AgrupadaNaSeguradora;
    public string? Rodape { get; set; }
    public StatusImportacaoExtrato Status { get; set; } = StatusImportacaoExtrato.EmRevisao;

    // Leitura
    /// <summary>Quem leu o PDF ("Leitor local de PDF"; importações antigas guardam o modelo de IA usado).</summary>
    public string? ModeloIa { get; set; }
    public int TokensEntrada { get; set; }
    public int TokensSaida { get; set; }
    public string? AvisosLeitura { get; set; }

    public DateTime CriadoEm { get; set; } = DateTime.Now;
    public string? CriadoPor { get; set; }
    public DateTime? EmitidaEm { get; set; }
    public string? EmitidaPor { get; set; }

    public List<ItemExtrato> Itens { get; set; } = [];

    /// <summary>Null quando o extrato não traz total impresso.</summary>
    public bool? TotalConfere => TotalImpresso is { } t ? Math.Abs(t - TotalLido) <= 0.01m : null;
}

/// <summary>Uma linha de comissão do extrato.</summary>
public class ItemExtrato
{
    public int Id { get; set; }
    public int ImportacaoId { get; set; }
    public ImportacaoExtrato? Importacao { get; set; }
    public int Ordem { get; set; }

    public string Segurado { get; set; } = string.Empty;
    public string? DocumentoSegurado { get; set; }
    public string? NumeroApolice { get; set; }
    public string? Endosso { get; set; }
    public string? Proposta { get; set; }
    public string? Parcela { get; set; }
    public string? Ramo { get; set; }
    public decimal? Premio { get; set; }
    public decimal? PercentualComissao { get; set; }
    public decimal ValorComissao { get; set; }

    public bool Selecionado { get; set; } = true;

    // Vínculo com o gestor
    public int? ApoliceId { get; set; }
    public int? SeguroNovoId { get; set; }
    public string? Vinculo { get; set; }

    /// <summary>Nota emitida para esta linha (na emissão agrupada, todas apontam para a mesma).</summary>
    public int? NotaId { get; set; }
    public NotaFiscalServico? Nota { get; set; }
}
