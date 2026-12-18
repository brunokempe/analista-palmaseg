namespace AnalistaPalmaseg.Core.Models;

public enum StatusNota
{
    Rascunho = 0,
    NaFila = 1,
    Transmitindo = 2,
    Autorizada = 3,
    Rejeitada = 4,
    Erro = 5,
    Cancelada = 6,
    Substituida = 7,
}

/// <summary>NFS-e (e a DPS que a origina). Uma linha por documento emitido ou em processamento.</summary>
public class NotaFiscalServico
{
    public int Id { get; set; }

    public int EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }
    public int ServicoId { get; set; }
    public ServicoNfse? Servico { get; set; }
    public int TomadorId { get; set; }
    public Tomador? Tomador { get; set; }

    // Identificação da DPS
    public string SerieDps { get; set; } = "1";
    public long? NumeroDps { get; set; }
    /// <summary>Id do infDPS (45 caracteres: "DPS" + município + tipo + inscrição + série + número).</summary>
    public string? IdDps { get; set; }
    public AmbienteNfse Ambiente { get; set; }

    public DateTime Competencia { get; set; }
    public DateTime? DataEmissao { get; set; }

    // Valores
    public decimal ValorServico { get; set; }
    public decimal DescontoIncondicionado { get; set; }
    public decimal AliquotaIss { get; set; }
    public decimal ValorIss { get; set; }
    public bool IssRetido { get; set; }
    public decimal AliquotaTributos { get; set; }
    public decimal TributosEstimados { get; set; }
    public decimal ValorLiquido { get; set; }

    public string Descricao { get; set; } = string.Empty;

    // Retorno da Sefin
    public StatusNota Status { get; set; } = StatusNota.Rascunho;
    public string? ChaveAcesso { get; set; }
    public string? NumeroNfse { get; set; }
    public DateTime? DataAutorizacao { get; set; }
    public string? XmlDps { get; set; }
    public string? XmlNfse { get; set; }
    public byte[]? DanfsePdf { get; set; }
    public string? CodigoRejeicao { get; set; }
    public string? MensagemRejeicao { get; set; }
    public string? Alertas { get; set; }

    // Fila
    public int Tentativas { get; set; }
    public DateTime? ProximaTentativaEm { get; set; }
    public DateTime? TransmitindoDesde { get; set; }

    // Substituição: esta nota substitui outra
    public int? NotaSubstituidaId { get; set; }
    public string? CodigoMotivoSubstituicao { get; set; }
    public string? MotivoSubstituicao { get; set; }

    // Vínculos futuros (importação de extrato, apólice)
    public string? ReferenciaExterna { get; set; }

    // Recebimento (conciliação financeira): o dinheiro da nota caiu na conta?
    public DateTime? RecebidoEm { get; set; }
    public decimal? ValorRecebido { get; set; }
    /// <summary>"Manual" ou "OFX" (lançamento do extrato bancário).</summary>
    public string? RecebimentoOrigem { get; set; }
    public string? RecebimentoObservacao { get; set; }
    public string? RecebimentoPor { get; set; }

    public string? EmitidaPor { get; set; }
    public DateTime CriadoEm { get; set; } = DateTime.Now;
    public DateTime? AtualizadoEm { get; set; }

    public List<EventoNfse> Eventos { get; set; } = [];
}
