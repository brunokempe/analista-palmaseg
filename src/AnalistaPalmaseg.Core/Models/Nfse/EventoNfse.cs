namespace AnalistaPalmaseg.Core.Models;

public enum TipoEventoNfse
{
    /// <summary>e101101 — cancelamento de NFS-e.</summary>
    Cancelamento = 101101,
    /// <summary>e105102 — cancelamento por substituição (gerado quando a substituta é autorizada).</summary>
    CancelamentoPorSubstituicao = 105102,
}

public enum StatusEventoNfse { Pendente = 0, Registrado = 1, Rejeitado = 2, Erro = 3 }

public class EventoNfse
{
    public int Id { get; set; }
    public int NotaId { get; set; }
    public NotaFiscalServico? Nota { get; set; }

    public TipoEventoNfse Tipo { get; set; }
    public int NumeroPedido { get; set; } = 1;
    public string CodigoMotivo { get; set; } = string.Empty;
    public string? Motivo { get; set; }

    public StatusEventoNfse Status { get; set; } = StatusEventoNfse.Pendente;
    public string? XmlPedido { get; set; }
    public string? XmlRetorno { get; set; }
    public string? CodigoErro { get; set; }
    public string? MensagemErro { get; set; }

    public DateTime CriadoEm { get; set; } = DateTime.Now;
    public DateTime? RegistradoEm { get; set; }
    public string? SolicitadoPor { get; set; }
}
