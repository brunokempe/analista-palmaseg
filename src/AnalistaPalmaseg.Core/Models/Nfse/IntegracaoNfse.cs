namespace AnalistaPalmaseg.Core.Models;

/// <summary>
/// Chave de API de um CNPJ emissor. O segredo só é mostrado na criação; aqui fica o SHA-256.
/// Formato entregue ao integrador: "nfse_{Prefixo}_{segredo}".
/// </summary>
public class ChaveApiNfse
{
    public int Id { get; set; }
    public int EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    /// <summary>Para quem é a chave (ex.: "Porto Seguro", "Sistema X").</summary>
    public string Nome { get; set; } = string.Empty;
    /// <summary>Parte pública, para achar a chave e mostrar na tela.</summary>
    public string Prefixo { get; set; } = string.Empty;
    public byte[] HashSegredo { get; set; } = [];
    /// <summary>Se a chave também pode cancelar notas (por padrão só emite e consulta).</summary>
    public bool PermiteCancelar { get; set; }

    public DateTime CriadaEm { get; set; }
    public string? CriadaPor { get; set; }
    public DateTime? UltimoUsoEm { get; set; }
    public DateTime? RevogadaEm { get; set; }
    public string? RevogadaPor { get; set; }

    public bool Ativa => RevogadaEm is null;
}

public enum SituacaoPedidoApi { Aceito = 1, Recusado = 2 }

/// <summary>Cada pedido de emissão recebido pela API (conferência API → nota).</summary>
public class PedidoApiNfse
{
    public long Id { get; set; }
    public int ChaveId { get; set; }
    public ChaveApiNfse? Chave { get; set; }
    public int EmissorId { get; set; }

    /// <summary>Identificador do integrador (idempotência: o mesmo valor devolve a mesma nota).</summary>
    public string Referencia { get; set; } = string.Empty;
    public string? HashCorpo { get; set; }
    public string Corpo { get; set; } = string.Empty;
    public DateTime RecebidoEm { get; set; }

    public SituacaoPedidoApi Situacao { get; set; }
    public string? Erro { get; set; }
    public int? NotaId { get; set; }
    public NotaFiscalServico? Nota { get; set; }

    // Resumo para a tela de conferência (sem abrir o JSON).
    public string? TomadorDocumento { get; set; }
    public string? TomadorNome { get; set; }
    public decimal? Valor { get; set; }
}

[Flags]
public enum EventosWebhook
{
    Nenhum = 0,
    NotaAutorizada = 1,
    NotaRejeitada = 2,
    NotaCancelada = 4,
    NotaSubstituida = 8,
    Todos = NotaAutorizada | NotaRejeitada | NotaCancelada | NotaSubstituida,
}

/// <summary>Destino de webhooks (avisos de mudança de situação das notas).</summary>
public class WebhookNfse
{
    public int Id { get; set; }
    /// <summary>null = notas de todos os CNPJs.</summary>
    public int? EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    public string Nome { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    /// <summary>Segredo do HMAC, cifrado com a chave mestra (precisa ser lido para assinar).</summary>
    public byte[] SegredoCifrado { get; set; } = [];
    public EventosWebhook Eventos { get; set; } = EventosWebhook.Todos;
    public bool Ativo { get; set; } = true;

    public DateTime CriadoEm { get; set; }
    public string? CriadoPor { get; set; }
}

public enum StatusEntregaWebhook { Pendente = 0, Entregue = 1, Falhou = 2 }

/// <summary>Uma entrega de webhook (outbox): gravada junto com a mudança da nota e enviada pelo worker.</summary>
public class EntregaWebhookNfse
{
    public long Id { get; set; }
    public int WebhookId { get; set; }
    public WebhookNfse? Webhook { get; set; }
    public int? NotaId { get; set; }
    public NotaFiscalServico? Nota { get; set; }

    /// <summary>Ex.: "nota.autorizada". Também vai no cabeçalho X-Nfse-Evento.</summary>
    public string Evento { get; set; } = string.Empty;
    /// <summary>Id estável do evento (o receptor usa para ignorar repetições).</summary>
    public Guid EventoId { get; set; }
    public string Corpo { get; set; } = string.Empty;

    public StatusEntregaWebhook Status { get; set; }
    public int Tentativas { get; set; }
    public DateTime CriadaEm { get; set; }
    public DateTime? ProximaTentativaEm { get; set; }
    public DateTime? EnviandoDesde { get; set; }
    public DateTime? EntregueEm { get; set; }
    public int? UltimoStatusHttp { get; set; }
    public string? UltimoErro { get; set; }
}
