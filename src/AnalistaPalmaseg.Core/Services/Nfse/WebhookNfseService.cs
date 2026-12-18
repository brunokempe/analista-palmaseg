using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Corpo enviado em cada webhook.</summary>
public record EventoWebhookApi(Guid Id, string Evento, DateTime OcorridoEm, NotaApi? Nota);

/// <summary>
/// Assinatura dos webhooks (mesmo esquema de Stripe/GitHub): cabeçalho
/// <c>X-Nfse-Assinatura: t={unix},v1={hex(HMAC-SHA256(segredo, t + "." + corpo))}</c>.
/// O receptor recalcula, compara e recusa se t estiver a mais de 5 minutos do relógio dele.
/// </summary>
public static class AssinaturaWebhook
{
    public const string Cabecalho = "X-Nfse-Assinatura";
    public static readonly TimeSpan Tolerancia = TimeSpan.FromMinutes(5);

    public static string Assinar(string segredo, string corpo, DateTimeOffset quando)
    {
        var t = quando.ToUnixTimeSeconds();
        return $"t={t},v1={Hmac(segredo, t, corpo)}";
    }

    public static bool Verificar(string segredo, string corpo, string? cabecalho, DateTimeOffset agora)
    {
        if (cabecalho is null) return false;
        long? t = null;
        var assinaturas = new List<string>();
        foreach (var parte in cabecalho.Split(','))
        {
            var kv = parte.Trim().Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0] == "t" && long.TryParse(kv[1], out var tt)) t = tt;
            else if (kv[0] == "v1") assinaturas.Add(kv[1]);
        }
        if (t is null || assinaturas.Count == 0) return false;
        if ((agora - DateTimeOffset.FromUnixTimeSeconds(t.Value)).Duration() > Tolerancia) return false;
        var esperado = Encoding.ASCII.GetBytes(Hmac(segredo, t.Value, corpo));
        return assinaturas.Any(a => CryptographicOperations.FixedTimeEquals(esperado, Encoding.ASCII.GetBytes(a)));
    }

    private static string Hmac(string segredo, long t, string corpo) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), Encoding.UTF8.GetBytes($"{t}.{corpo}"))).ToLowerInvariant();
}

/// <summary>Grava as entregas de webhook na mesma transação da mudança da nota (outbox).</summary>
public static class WebhooksNfse
{
    public const string Autorizada = "nota.autorizada";
    public const string Rejeitada = "nota.rejeitada";
    public const string Cancelada = "nota.cancelada";
    public const string Substituida = "nota.substituida";
    public const string Teste = "teste";

    public static (string Nome, EventosWebhook Flag)? EventoDe(StatusNota status) => status switch
    {
        StatusNota.Autorizada => (Autorizada, EventosWebhook.NotaAutorizada),
        StatusNota.Rejeitada or StatusNota.Erro => (Rejeitada, EventosWebhook.NotaRejeitada),
        StatusNota.Cancelada => (Cancelada, EventosWebhook.NotaCancelada),
        StatusNota.Substituida => (Substituida, EventosWebhook.NotaSubstituida),
        _ => null,
    };

    /// <summary>Enfileira o aviso da situação atual da nota para cada webhook interessado. Não salva: quem chama salva junto.</summary>
    public static async Task EnfileirarAsync(AppDbContext ctx, NotaFiscalServico nota, CancellationToken ct = default)
    {
        if (EventoDe(nota.Status) is not { } ev) return;
        var webhooks = await ctx.WebhooksNfse.AsNoTracking()
            .Where(w => w.Ativo && (w.EmissorId == null || w.EmissorId == nota.EmissorId)).ToListAsync(ct);
        webhooks = webhooks.Where(w => w.Eventos.HasFlag(ev.Flag)).ToList();
        if (webhooks.Count == 0) return;

        var cnpj = nota.Emissor?.Cnpj ?? await ctx.EmissoresNfse.Where(e => e.Id == nota.EmissorId).Select(e => e.Cnpj).FirstAsync(ct);
        string? referencia = null;
        if (JsonApi.PedidoDaNota(nota.ReferenciaExterna) is { } pid)
            referencia = await ctx.PedidosApiNfse.Where(p => p.Id == pid).Select(p => p.Referencia).FirstOrDefaultAsync(ct);
        // Não pendura o tomador na nota rastreada (evita o EF tentar gravá-lo); só usa para o corpo.
        var tomador = nota.Tomador ?? await ctx.Tomadores.AsNoTracking().FirstOrDefaultAsync(t => t.Id == nota.TomadorId, ct);

        var dados = JsonApi.Nota(nota, cnpj, referencia, tomador);
        foreach (var w in webhooks)
            Adicionar(ctx, w.Id, nota.Id, ev.Nome, dados);
    }

    internal static void Adicionar(AppDbContext ctx, int webhookId, int? notaId, string evento, NotaApi? dados)
    {
        var id = Guid.NewGuid();
        var agora = DateTime.Now;
        ctx.EntregasWebhookNfse.Add(new EntregaWebhookNfse
        {
            WebhookId = webhookId, NotaId = notaId == 0 ? null : notaId, Evento = evento, EventoId = id,
            Corpo = JsonSerializer.Serialize(new EventoWebhookApi(id, evento, agora, dados), JsonApi.Opcoes),
            Status = StatusEntregaWebhook.Pendente, CriadaEm = agora,
        });
    }
}

/// <summary>HttpClient dos webhooks (separado para os testes trocarem o handler).</summary>
public class WebhookEnviador(HttpMessageHandler? handler = null)
{
    public HttpClient Http { get; } = new(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };
}

public record WebhookSalvo(WebhookNfse Webhook, string? SegredoNovo);

public class WebhookNfseService(
    IDbContextFactory<AppDbContext> contextFactory,
    ProtetorSegredos protetor,
    WebhookEnviador enviador)
{
    public const int MaxTentativas = 8;
    private static readonly TimeSpan[] Intervalos =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1),
         TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12)];
    private static readonly TimeSpan TimeoutEnvio = TimeSpan.FromMinutes(2);

    public static TimeSpan Backoff(int tentativas) => Intervalos[Math.Clamp(tentativas - 1, 0, Intervalos.Length - 1)];

    /// <summary>Aceita só https (http apenas para localhost, em testes).</summary>
    public static void ValidarUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
            throw new InvalidOperationException("Informe uma URL completa (https://...).");
        if (u.Scheme == Uri.UriSchemeHttp && !u.IsLoopback)
            throw new InvalidOperationException("Use https: o aviso leva dados das notas e precisa ir criptografado.");
        if (!string.IsNullOrEmpty(u.UserInfo))
            throw new InvalidOperationException("Não coloque usuário e senha na URL; o receptor confere a assinatura.");
    }

    public async Task<List<WebhookNfse>> ListarAsync()
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var lista = await ctx.WebhooksNfse.AsNoTracking().Include(w => w.Emissor).OrderBy(w => w.Nome).ToListAsync();
        foreach (var w in lista) w.SegredoCifrado = [];
        return lista;
    }

    /// <summary>Cria ou altera. Num webhook novo gera o segredo e devolve em <see cref="WebhookSalvo.SegredoNovo"/>.</summary>
    public async Task<WebhookSalvo> SalvarAsync(WebhookNfse dados, string? quem)
    {
        dados.Nome = (dados.Nome ?? "").Trim();
        dados.Url = (dados.Url ?? "").Trim();
        if (dados.Nome.Length == 0) throw new InvalidOperationException("Informe um nome para o webhook.");
        ValidarUrl(dados.Url);
        if (dados.Eventos == EventosWebhook.Nenhum) throw new InvalidOperationException("Escolha pelo menos um evento.");

        await using var ctx = await contextFactory.CreateDbContextAsync();
        string? segredo = null;
        WebhookNfse w;
        if (dados.Id == 0)
        {
            if (!protetor.Configurado) throw new InvalidOperationException("Configure a chave mestra (Nfse:ChaveMestra) antes de criar webhooks.");
            segredo = NovoSegredo();
            w = new WebhookNfse { SegredoCifrado = protetor.CifrarTexto(segredo), CriadoEm = DateTime.Now, CriadoPor = quem };
            ctx.WebhooksNfse.Add(w);
        }
        else
        {
            w = await ctx.WebhooksNfse.FirstOrDefaultAsync(x => x.Id == dados.Id) ?? throw new InvalidOperationException("Webhook não encontrado.");
        }
        w.Nome = dados.Nome;
        w.Url = dados.Url;
        w.EmissorId = dados.EmissorId;
        w.Eventos = dados.Eventos;
        w.Ativo = dados.Ativo;
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.WebhookSalvo, quem,
            $"Webhook \"{w.Nome}\" {(dados.Id == 0 ? "criado" : "alterado")}: {w.Url} ({w.Eventos}){(w.Ativo ? "" : ", desativado")}.",
            emissorId: w.EmissorId);
        await ctx.SaveChangesAsync();
        w.SegredoCifrado = [];
        return new WebhookSalvo(w, segredo);
    }

    public async Task<string> GerarNovoSegredoAsync(int id, string? quem)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var w = await ctx.WebhooksNfse.FirstOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Webhook não encontrado.");
        var segredo = NovoSegredo();
        w.SegredoCifrado = protetor.CifrarTexto(segredo);
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.WebhookSalvo, quem, $"Novo segredo gerado para o webhook \"{w.Nome}\".", emissorId: w.EmissorId);
        await ctx.SaveChangesAsync();
        return segredo;
    }

    public async Task ExcluirAsync(int id, string? quem)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var w = await ctx.WebhooksNfse.FirstOrDefaultAsync(x => x.Id == id);
        if (w is null) return;
        ctx.WebhooksNfse.Remove(w);
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.WebhookExcluido, quem, $"Webhook \"{w.Nome}\" ({w.Url}) excluído.", emissorId: w.EmissorId);
        await ctx.SaveChangesAsync();
    }

    /// <summary>Manda um evento "teste" (sem nota) para conferir URL e assinatura.</summary>
    public async Task EnviarTesteAsync(int id)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        if (!await ctx.WebhooksNfse.AnyAsync(w => w.Id == id)) throw new InvalidOperationException("Webhook não encontrado.");
        WebhooksNfse.Adicionar(ctx, id, null, WebhooksNfse.Teste, null);
        await ctx.SaveChangesAsync();
    }

    public async Task<List<EntregaWebhookNfse>> GetEntregasAsync(int? webhookId, StatusEntregaWebhook? status, int limite = 500)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.EntregasWebhookNfse.AsNoTracking().Include(e => e.Webhook).AsQueryable();
        if (webhookId is not null) q = q.Where(e => e.WebhookId == webhookId);
        if (status is not null) q = q.Where(e => e.Status == status);
        var lista = await q.OrderByDescending(e => e.Id).Take(limite).ToListAsync();
        foreach (var e in lista) if (e.Webhook is not null) e.Webhook.SegredoCifrado = [];
        return lista;
    }

    /// <summary>Põe de novo na fila (entregas que falharam, ou para reenviar uma entregue).</summary>
    public async Task ReenviarAsync(long entregaId)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        await ctx.EntregasWebhookNfse.Where(e => e.Id == entregaId).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.Status, StatusEntregaWebhook.Pendente)
            .SetProperty(e => e.Tentativas, 0)
            .SetProperty(e => e.ProximaTentativaEm, (DateTime?)null)
            .SetProperty(e => e.EnviandoDesde, (DateTime?)null));
    }

    // ── Envio (worker) ────────────────────────────────────────────────

    /// <summary>Envia a próxima entrega pendente. Várias estações/servidores podem rodar juntos (SKIP LOCKED). False = fila vazia.</summary>
    public async Task<bool> ProcessarProximaAsync(CancellationToken ct = default)
    {
        long? id;
        await using (var ctx = await contextFactory.CreateDbContextAsync(ct))
        {
            // No SQL puro o EF tipa DateTime como timestamptz; as colunas são "timestamp without time zone".
            var agoraLocal = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified);
            var agora = new Npgsql.NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Timestamp, Value = agoraLocal };
            var travada = new Npgsql.NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Timestamp, Value = agoraLocal - TimeoutEnvio };
            id = (await ctx.Database.SqlQuery<long>($"""
                UPDATE "EntregasWebhookNfse"
                SET "EnviandoDesde" = {agora}, "Tentativas" = "Tentativas" + 1
                WHERE "Id" = (
                    SELECT "Id" FROM "EntregasWebhookNfse"
                    WHERE "Status" = {(int)StatusEntregaWebhook.Pendente}
                      AND ("ProximaTentativaEm" IS NULL OR "ProximaTentativaEm" <= {agora})
                      AND ("EnviandoDesde" IS NULL OR "EnviandoDesde" < {travada})
                    ORDER BY "Id" FOR UPDATE SKIP LOCKED LIMIT 1)
                RETURNING "Id" AS "Value"
                """).ToListAsync(ct)).Cast<long?>().FirstOrDefault();
        }
        if (id is null) return false;
        await EnviarAsync(id.Value, ct);
        return true;
    }

    private async Task EnviarAsync(long id, CancellationToken ct)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var entrega = await ctx.EntregasWebhookNfse.Include(e => e.Webhook).FirstAsync(e => e.Id == id, ct);
        var w = entrega.Webhook!;
        if (!w.Ativo)
        {
            Finalizar(entrega, StatusEntregaWebhook.Falhou, null, "Webhook desativado.");
            await ctx.SaveChangesAsync(CancellationToken.None);
            return;
        }

        int? http = null;
        string? erro;
        try
        {
            var segredo = protetor.DecifrarTexto(w.SegredoCifrado);
            using var req = new HttpRequestMessage(HttpMethod.Post, w.Url)
            {
                Content = new StringContent(entrega.Corpo, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add(AssinaturaWebhook.Cabecalho, AssinaturaWebhook.Assinar(segredo, entrega.Corpo, DateTimeOffset.Now));
            req.Headers.Add("X-Nfse-Evento", entrega.Evento);
            req.Headers.Add("X-Nfse-Evento-Id", entrega.EventoId.ToString());
            req.Headers.Add("X-Nfse-Tentativa", entrega.Tentativas.ToString());
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("Gestor-NFSe-Webhook", "1.0"));
            using var resp = await enviador.Http.SendAsync(req, ct);
            http = (int)resp.StatusCode;
            if (resp.IsSuccessStatusCode)
            {
                Finalizar(entrega, StatusEntregaWebhook.Entregue, http, null);
                entrega.EntregueEm = DateTime.Now;
                await ctx.SaveChangesAsync(CancellationToken.None);
                return;
            }
            var corpo = await resp.Content.ReadAsStringAsync(ct);
            corpo = corpo.Trim();
            erro = corpo.Length == 0 ? $"HTTP {http}" : $"HTTP {http}: {(corpo.Length > 300 ? corpo[..300] : corpo)}";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            erro = ex is TaskCanceledException ? "Sem resposta em 15 segundos." : ex.Message;
        }

        if (entrega.Tentativas >= MaxTentativas)
            Finalizar(entrega, StatusEntregaWebhook.Falhou, http, erro);
        else
        {
            entrega.UltimoStatusHttp = http;
            entrega.UltimoErro = erro is { Length: > 2000 } ? erro[..2000] : erro;
            entrega.EnviandoDesde = null;
            entrega.ProximaTentativaEm = DateTime.Now.Add(Backoff(entrega.Tentativas));
        }
        await ctx.SaveChangesAsync(CancellationToken.None);
    }

    private static void Finalizar(EntregaWebhookNfse e, StatusEntregaWebhook status, int? http, string? erro)
    {
        e.Status = status;
        e.UltimoStatusHttp = http;
        e.UltimoErro = erro is { Length: > 2000 } ? erro[..2000] : erro;
        e.EnviandoDesde = null;
        e.ProximaTentativaEm = null;
    }

    private static string NovoSegredo() => "whsec_" + ChaveApiNfseService.Base64Url(RandomNumberGenerator.GetBytes(32));
}
