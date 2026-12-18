using System.Threading.RateLimiting;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

// API de NFS-e do gestor: integradores (ex.: sistemas de seguradoras) emitem e consultam notas
// de UM CNPJ com uma chave criada em Notas fiscais › Integrações. Os avisos de mudança de
// situação saem pelos webhooks cadastrados na mesma tela.
//
// Configuração (variáveis de ambiente ou appsettings):
//   ConnectionStrings__Default  — mesmo banco do gestor
//   Nfse__ChaveMestra           — a mesma chave mestra do gestor (abre certificados e segredos de webhook)
//   Nfse__ProcessarFila         — true para este servidor também transmitir a fila e enviar webhooks

var builder = WebApplication.CreateBuilder(args);

var conn = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(conn))
    throw new InvalidOperationException("Defina ConnectionStrings__Default (o mesmo banco do gestor).");
builder.Services.AddDbContextFactory<AppDbContext>(o => o.UseNpgsql(conn));

var nfseOptions = builder.Configuration.GetSection("Nfse").Get<NfseOptions>() ?? new NfseOptions();
builder.Services.AddSingleton(nfseOptions);
builder.Services.AddSingleton<ProtetorSegredos>();
builder.Services.AddSingleton<ValidadorSchemaNfse>();
builder.Services.AddSingleton<SefinClient>();
builder.Services.AddSingleton<NfseFilaSinal>();
builder.Services.AddSingleton(new WebhookEnviador());
builder.Services.AddTransient<EmissorNfseService>();
builder.Services.AddTransient<CadastroNfseService>();
builder.Services.AddTransient<NotaFiscalService>();
builder.Services.AddTransient<WebhookNfseService>();
builder.Services.AddTransient<ChaveApiNfseService>();
builder.Services.AddTransient<ApiNfseService>();
builder.Services.AddHostedService<NfseFilaWorker>();

builder.Services.Configure<JsonOptions>(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonApi.Opcoes.PropertyNamingPolicy;
    foreach (var c in JsonApi.Opcoes.Converters) o.SerializerOptions.Converters.Add(c);
});
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 256 * 1024);

// Limite por chave (o prefixo identifica a chave sem precisar do banco).
var porMinuto = builder.Configuration.GetValue("Api:RequisicoesPorMinuto", 120);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(Autenticacao.Particao(ctx), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = porMinuto, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
        }));
    o.OnRejected = async (c, ct) =>
    {
        c.HttpContext.Response.Headers.RetryAfter = "60";
        await c.HttpContext.Response.WriteAsJsonAsync(new ErroApi($"Limite de {porMinuto} requisições por minuto atingido."), ct);
    };
});

builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info = new OpenApiInfo
    {
        Title = "Gestor — API de NFS-e",
        Version = "v1",
        Description = """
            Emissão e consulta de NFS-e (padrão nacional) de um CNPJ do gestor.

            **Autenticação:** `Authorization: Bearer nfse_...` com a chave criada em Notas fiscais › Integrações.
            Cada chave enxerga só o CNPJ para o qual foi criada.

            **Idempotência:** `referencia` é o identificador do pedido no seu sistema. Repetir o mesmo pedido
            devolve a mesma nota (200); a mesma referência com dados diferentes devolve 409.

            **Fluxo:** o POST devolve 202 com a nota `na_fila`. A transmissão à Sefin é assíncrona: acompanhe por
            webhook (`nota.autorizada`, `nota.rejeitada`, `nota.cancelada`, `nota.substituida`) ou consultando `GET /v1/notas/{id}`.

            **Webhooks:** POST JSON com `X-Nfse-Evento`, `X-Nfse-Evento-Id` e
            `X-Nfse-Assinatura: t={unix},v1={hex(HMAC-SHA256(segredo, t + "." + corpo))}`. Responda 2xx em até 15 s;
            sem isso há novas tentativas (1 min, 5 min, 15 min, 1 h, 3 h, 6 h, 12 h). Use o id do evento para ignorar repetições.
            """,
    };
    doc.Components ??= new OpenApiComponents();
    doc.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    doc.Components.SecuritySchemes["chave"] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "nfse_{prefixo}_{segredo}",
        Description = "Chave de API do CNPJ.",
    };
    doc.Security ??= [];
    doc.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("chave", doc)] = [] });
    return Task.CompletedTask;
}));

var app = builder.Build();

app.UseRateLimiter();
app.MapOpenApi("/openapi/{documentName}.json");
app.MapGet("/", () => Results.Redirect("/openapi/v1.json")).ExcludeFromDescription();
app.MapGet("/saude", async (IDbContextFactory<AppDbContext> f, CancellationToken ct) =>
{
    await using var ctx = await f.CreateDbContextAsync(ct);
    return await ctx.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ok" }) : Results.StatusCode(503);
}).WithSummary("Verifica se a API está no ar e alcança o banco.").ExcludeFromDescription();

var v1 = app.MapGroup("/v1").AddEndpointFilter<Autenticacao>().WithTags("NFS-e");

v1.MapGet("/emissor", async (HttpContext http, ApiNfseService api, CancellationToken ct) =>
        Results.Json(await api.EmissorAsync(Autenticacao.Chave(http), ct), JsonApi.Opcoes))
    .WithSummary("Dados do CNPJ da chave, se a emissão está liberada e os serviços (servicoId).")
    .Produces<EmissorApi>();

v1.MapPost("/notas", async (HttpContext http, EmitirNotaApi? pedido, ApiNfseService api, CancellationToken ct) =>
        Responder(await api.EmitirAsync(Autenticacao.Chave(http), pedido, ct)))
    .WithSummary("Pede a emissão de uma NFS-e (vai para a fila de transmissão).")
    .Produces<NotaApi>(StatusCodes.Status202Accepted)
    .Produces<NotaApi>(StatusCodes.Status200OK)
    .Produces<ErroApi>(StatusCodes.Status400BadRequest)
    .Produces<ErroApi>(StatusCodes.Status409Conflict)
    .Produces<ErroApi>(StatusCodes.Status422UnprocessableEntity);

v1.MapGet("/notas", async (HttpContext http, ApiNfseService api, string? referencia, string? situacao, DateTime? desde,
        int? pagina, int? tamanhoPagina, CancellationToken ct) =>
        Responder(await api.ListarAsync(Autenticacao.Chave(http), referencia, situacao, desde, pagina ?? 1, tamanhoPagina ?? 50, ct)))
    .WithSummary("Lista notas do CNPJ (filtros: referencia, situacao, desde = alteradas a partir de).")
    .Produces<PaginaApi<NotaApi>>();

v1.MapGet("/notas/{id:int}", async (HttpContext http, int id, ApiNfseService api, CancellationToken ct) =>
        Responder(await api.ConsultarAsync(Autenticacao.Chave(http), id, ct)))
    .WithSummary("Situação de uma nota.")
    .Produces<NotaApi>().Produces<ErroApi>(StatusCodes.Status404NotFound);

v1.MapGet("/notas/{id:int}/xml", async (HttpContext http, int id, ApiNfseService api) =>
    {
        var (status, xml, erro) = await api.XmlAsync(Autenticacao.Chave(http), id);
        return xml is null ? Results.Json(new ErroApi(erro!), JsonApi.Opcoes, statusCode: status) : Results.Text(xml, "application/xml");
    })
    .WithSummary("XML da NFS-e autorizada (ou da DPS enquanto não autorizada).");

v1.MapGet("/notas/{id:int}/danfse", async (HttpContext http, int id, ApiNfseService api, CancellationToken ct) =>
    {
        var (status, pdf, erro) = await api.DanfseAsync(Autenticacao.Chave(http), id, ct);
        return pdf is null ? Results.Json(new ErroApi(erro!), JsonApi.Opcoes, statusCode: status) : Results.File(pdf, "application/pdf", $"NFSe_{id}.pdf");
    })
    .WithSummary("PDF do DANFSe.");

v1.MapPost("/notas/{id:int}/cancelamento", async (HttpContext http, int id, CancelarNotaApi? req, ApiNfseService api, CancellationToken ct) =>
        Responder(await api.CancelarAsync(Autenticacao.Chave(http), id, req, ct)))
    .WithSummary("Cancela uma nota autorizada (só chaves com permissão de cancelar). Códigos: 1 erro na emissão, 2 serviço não prestado, 9 outros.")
    .Produces<NotaApi>().Produces<ErroApi>(StatusCodes.Status403Forbidden).Produces<ErroApi>(StatusCodes.Status422UnprocessableEntity);

app.Run();

static IResult Responder(RespostaApi r) => Results.Json(r.Corpo, JsonApi.Opcoes, statusCode: r.Status);

/// <summary>Confere a chave em toda rota /v1 e guarda no HttpContext.</summary>
internal sealed class Autenticacao(ChaveApiNfseService chaves) : IEndpointFilter
{
    private const string Item = "nfse.chave";

    public static ChaveApiNfse Chave(HttpContext http) => (ChaveApiNfse)http.Items[Item]!;

    public static string? Texto(HttpContext http) =>
        http.Request.Headers.Authorization.FirstOrDefault() ?? http.Request.Headers["X-Api-Key"].FirstOrDefault();

    /// <summary>Partição do limite: o prefixo da chave (ou o IP, sem chave).</summary>
    public static string Particao(HttpContext http)
    {
        var t = Texto(http);
        var i = t?.IndexOf(ChaveApiNfseService.Inicio, StringComparison.Ordinal) ?? -1;
        return i >= 0 && t!.Length >= i + 17 ? "k:" + t.Substring(i + 5, 12) : "ip:" + http.Connection.RemoteIpAddress;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var chave = await chaves.AutenticarAsync(Texto(ctx.HttpContext), ctx.HttpContext.RequestAborted);
        if (chave is null)
        {
            ctx.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
            return Results.Json(new ErroApi("Chave de API ausente, inválida ou revogada."), JsonApi.Opcoes, statusCode: 401);
        }
        ctx.HttpContext.Items[Item] = chave;
        return await next(ctx);
    }
}

public partial class Program;
