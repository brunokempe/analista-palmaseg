namespace AnalistaPalmaseg.Core.Models;

public enum AcaoAuditoriaNfse
{
    NotaEnviada = 1,
    NotaCorrigida = 2,
    SubstitutaEnviada = 3,
    CancelamentoPedido = 4,
    NotaCancelada = 5,
    CancelamentoRecusado = 6,

    EmissorCriado = 10,
    EmissorAlterado = 11,
    CertificadoCarregado = 12,
    AliquotaInformada = 13,

    AcessoConcedido = 20,
    AcessoRevogado = 21,

    ExtratoImportado = 30,
    ExtratoEmitido = 31,
    ExtratoDescartado = 32,

    PacoteContadorGerado = 40,

    ChaveApiCriada = 50,
    ChaveApiRevogada = 51,
    WebhookSalvo = 52,
    WebhookExcluido = 53,

    RecebimentoMarcado = 60,
    RecebimentoDesfeito = 61,
    ExtratoBancarioImportado = 62,
}

/// <summary>
/// Trilha de auditoria das notas fiscais: quem fez o quê e quando. Gravada na mesma transação
/// da ação; não é alterada nem apagada pelo sistema.
/// </summary>
public class AuditoriaNfse
{
    public long Id { get; set; }
    public DateTime Quando { get; set; }
    public string? Usuario { get; set; }
    public AcaoAuditoriaNfse Acao { get; set; }
    public string Descricao { get; set; } = string.Empty;

    public int? EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }
    public int? NotaId { get; set; }
    public NotaFiscalServico? Nota { get; set; }
}
