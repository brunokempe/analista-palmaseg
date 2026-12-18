using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnalistaPalmaseg.Core.Services.Nfse;

// ── Contratos da API (os mesmos objetos vão nas respostas e nos webhooks) ─────

public record TomadorApi(
    string Documento,
    string Nome,
    string? Email = null,
    string? Telefone = null,
    string? Cep = null,
    string? Logradouro = null,
    string? Numero = null,
    string? Complemento = null,
    string? Bairro = null,
    string? CodigoMunicipioIbge = null,
    string? Uf = null);

/// <summary>Pedido de emissão. <c>Referencia</c> é o identificador do integrador e garante que repetir o envio não duplica a nota.</summary>
public record EmitirNotaApi(
    string Referencia,
    TomadorApi Tomador,
    decimal Valor,
    string? Descricao = null,
    DateTime? Competencia = null,
    int? ServicoId = null,
    decimal Desconto = 0m,
    bool? IssRetido = null);

public record TomadorResumoApi(string Documento, string Nome);

public record NotaApi(
    int Id,
    string? Referencia,
    string Situacao,
    string CnpjEmissor,
    string Ambiente,
    string? SerieDps,
    long? NumeroDps,
    string? NumeroNfse,
    string? ChaveAcesso,
    DateTime Competencia,
    DateTime? AutorizadaEm,
    TomadorResumoApi? Tomador,
    decimal Valor,
    decimal Desconto,
    decimal ValorIss,
    bool IssRetido,
    decimal ValorLiquido,
    string? CodigoErro,
    string? MensagemErro,
    int? SubstituiNotaId);

public record CancelarNotaApi(string Codigo, string Motivo);

public record ServicoApi(int Id, string Nome, string CodigoTributacaoNacional);
public record EmissorApi(string Cnpj, string RazaoSocial, string Ambiente, bool EmissaoLiberada, IReadOnlyList<string> Pendencias,
    IReadOnlyList<ServicoApi> Servicos);

public record PaginaApi<T>(IReadOnlyList<T> Itens, int Pagina, int TamanhoPagina, bool TemMais);

public record ErroApi(string Erro, IReadOnlyList<string>? Detalhes = null);

/// <summary>Resposta de uma operação: código HTTP + corpo (NotaApi, ErroApi, ...).</summary>
public record RespostaApi(int Status, object? Corpo)
{
    public static RespostaApi Erro(int status, string mensagem) => new(status, new ErroApi(mensagem));
}

public static class JsonApi
{
    public static readonly JsonSerializerOptions Opcoes = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static string Situacao(StatusNota s) => s switch
    {
        StatusNota.Rascunho => "rascunho",
        StatusNota.NaFila => "na_fila",
        StatusNota.Transmitindo => "transmitindo",
        StatusNota.Autorizada => "autorizada",
        StatusNota.Rejeitada => "rejeitada",
        StatusNota.Erro => "erro",
        StatusNota.Cancelada => "cancelada",
        StatusNota.Substituida => "substituida",
        _ => s.ToString().ToLowerInvariant(),
    };

    public static NotaApi Nota(NotaFiscalServico n, string cnpjEmissor, string? referencia, Tomador? tomador = null) => new(
        n.Id, referencia, Situacao(n.Status), cnpjEmissor,
        n.Ambiente == AmbienteNfse.Producao ? "producao" : "homologacao",
        n.SerieDps, n.NumeroDps, n.NumeroNfse, n.ChaveAcesso, n.Competencia, n.DataAutorizacao,
        (tomador ?? n.Tomador) is { } t ? new TomadorResumoApi(t.Documento, t.Nome) : null,
        n.ValorServico, n.DescontoIncondicionado, n.ValorIss, n.IssRetido, n.ValorLiquido,
        n.Status is StatusNota.Rejeitada or StatusNota.Erro ? n.CodigoRejeicao : null,
        n.Status is StatusNota.Rejeitada or StatusNota.Erro ? n.MensagemRejeicao : null,
        n.NotaSubstituidaId);

    /// <summary>"API:{pedidoId}" na ReferenciaExterna da nota liga a nota ao pedido.</summary>
    public static string ReferenciaNota(long pedidoId) => $"API:{pedidoId}";

    public static long? PedidoDaNota(string? referenciaExterna) =>
        referenciaExterna is { } r && r.StartsWith("API:") && long.TryParse(r.AsSpan(4), out var id) ? id : null;
}

// ── Chaves de API ──────────────────────────────────────────────────────────

public record ChaveCriada(ChaveApiNfse Chave, string Segredo);

public class ChaveApiNfseService(IDbContextFactory<AppDbContext> contextFactory)
{
    public const string Inicio = "nfse_";

    public static byte[] Hash(string segredo) => SHA256.HashData(Encoding.UTF8.GetBytes(segredo));

    public async Task<List<ChaveApiNfse>> ListarAsync(int? emissorId = null)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.ChavesApiNfse.AsNoTracking().Include(c => c.Emissor).AsQueryable();
        if (emissorId is not null) q = q.Where(c => c.EmissorId == emissorId);
        var lista = await q.OrderBy(c => c.RevogadaEm != null).ThenByDescending(c => c.CriadaEm).ToListAsync();
        foreach (var c in lista) c.HashSegredo = [];
        return lista;
    }

    /// <summary>Cria a chave e devolve o texto completo — é a única vez que ele aparece.</summary>
    public async Task<ChaveCriada> CriarAsync(int emissorId, string nome, bool permiteCancelar, string? quem)
    {
        nome = (nome ?? "").Trim();
        if (nome.Length == 0) throw new InvalidOperationException("Informe para quem é a chave (ex.: \"Porto Seguro\").");
        if (nome.Length > 100) throw new InvalidOperationException("Nome da chave com no máximo 100 caracteres.");

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var emissor = await ctx.EmissoresNfse.FirstOrDefaultAsync(e => e.Id == emissorId)
            ?? throw new InvalidOperationException("Emissor não encontrado.");

        var prefixo = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var segredo = Base64Url(RandomNumberGenerator.GetBytes(32));
        var chave = new ChaveApiNfse
        {
            EmissorId = emissorId, Nome = nome, Prefixo = prefixo, HashSegredo = Hash(segredo),
            PermiteCancelar = permiteCancelar, CriadaEm = DateTime.Now, CriadaPor = quem,
        };
        ctx.ChavesApiNfse.Add(chave);
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.ChaveApiCriada, quem,
            $"Chave de API \"{nome}\" ({prefixo}) criada para {emissor.RazaoSocial} ({Auditoria.Cnpj(emissor.Cnpj)})" +
            (permiteCancelar ? ", pode cancelar." : ", só emite e consulta."), emissor: emissor);
        await ctx.SaveChangesAsync();
        chave.HashSegredo = [];
        return new ChaveCriada(chave, $"{Inicio}{prefixo}_{segredo}");
    }

    public async Task RevogarAsync(int id, string? quem)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var chave = await ctx.ChavesApiNfse.Include(c => c.Emissor).FirstOrDefaultAsync(c => c.Id == id)
            ?? throw new InvalidOperationException("Chave não encontrada.");
        if (chave.RevogadaEm is not null) return;
        chave.RevogadaEm = DateTime.Now;
        chave.RevogadaPor = quem;
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.ChaveApiRevogada, quem,
            $"Chave de API \"{chave.Nome}\" ({chave.Prefixo}) revogada.", emissor: chave.Emissor);
        await ctx.SaveChangesAsync();
    }

    /// <summary>Confere a chave recebida no cabeçalho. Devolve null se não existe, está revogada ou o segredo não bate.</summary>
    public async Task<ChaveApiNfse?> AutenticarAsync(string? texto, CancellationToken ct = default)
    {
        if (texto is null) return null;
        texto = texto.Trim();
        if (texto.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) texto = texto[7..].Trim();
        if (!texto.StartsWith(Inicio)) return null;
        var partes = texto[Inicio.Length..].Split('_', 2);
        if (partes.Length != 2 || partes[0].Length != 12 || partes[1].Length == 0) return null;

        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var chave = await ctx.ChavesApiNfse.Include(c => c.Emissor).FirstOrDefaultAsync(c => c.Prefixo == partes[0], ct);
        if (chave is null || chave.RevogadaEm is not null) return null;
        if (!CryptographicOperations.FixedTimeEquals(chave.HashSegredo, Hash(partes[1]))) return null;

        // Marca o uso no máximo uma vez por minuto (não escreve no banco a cada chamada).
        if (chave.UltimoUsoEm is null || DateTime.Now - chave.UltimoUsoEm > TimeSpan.FromMinutes(1))
        {
            chave.UltimoUsoEm = DateTime.Now;
            await ctx.SaveChangesAsync(ct);
        }
        chave.HashSegredo = [];
        return chave;
    }

    internal static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

// ── Pedidos pela API ──────────────────────────────────────────────────────

/// <summary>Linha da conferência: pedido recebido → nota → aviso ao integrador.</summary>
public record LinhaConferenciaApi(
    long PedidoId, DateTime RecebidoEm, string Chave, string Referencia, string? TomadorNome, string? TomadorDocumento,
    decimal? Valor, SituacaoPedidoApi Situacao, string? Erro,
    int? NotaId, StatusNota? StatusNota, string? NumeroNfse, decimal? ValorNota,
    StatusEntregaWebhook? Aviso, int Avisos)
{
    public string SituacaoTexto => Situacao == SituacaoPedidoApi.Recusado ? "Recusado" : "Aceito";
    public string NotaTexto => StatusNota is null ? "—" : $"{StatusNota}{(NumeroNfse is null ? "" : $" · NFS-e {NumeroNfse}")}";
    public string AvisoTexto => Avisos == 0 ? "—" : Aviso switch
    {
        StatusEntregaWebhook.Entregue => "Entregue",
        StatusEntregaWebhook.Falhou => "Falhou",
        _ => "Pendente",
    };
    /// <summary>Valor do pedido diferente do da nota (não deveria acontecer; sinaliza na tela).</summary>
    public bool Divergente => Valor is not null && ValorNota is not null && Valor != ValorNota;
    /// <summary>Precisa de atenção: recusado, nota rejeitada/erro ou aviso que falhou.</summary>
    public bool Atencao => Situacao == SituacaoPedidoApi.Recusado || StatusNota is Models.StatusNota.Rejeitada or Models.StatusNota.Erro
        || Aviso == StatusEntregaWebhook.Falhou || Divergente;
}

public class ApiNfseService(
    IDbContextFactory<AppDbContext> contextFactory,
    NotaFiscalService notas,
    CadastroNfseService cadastro,
    EmissorNfseService emissores)
{
    public const int TamanhoMaximoPagina = 100;

    public static string Usuario(ChaveApiNfse chave) => $"API · {chave.Nome}";

    public async Task<RespostaApi> EmitirAsync(ChaveApiNfse chave, EmitirNotaApi? req, CancellationToken ct = default)
    {
        if (req is null) return RespostaApi.Erro(400, "Corpo da requisição vazio ou inválido.");
        var referencia = (req.Referencia ?? "").Trim();
        if (referencia.Length is 0 or > 100)
            return RespostaApi.Erro(400, "Informe \"referencia\" (até 100 caracteres): o identificador do pedido no seu sistema.");

        var corpo = JsonSerializer.Serialize(req with { Referencia = referencia }, JsonApi.Opcoes);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(corpo))).ToLowerInvariant();

        PedidoApiNfse pedido;
        await using (var ctx = await contextFactory.CreateDbContextAsync(ct))
        {
            var existente = await ctx.PedidosApiNfse.FirstOrDefaultAsync(p => p.EmissorId == chave.EmissorId && p.Referencia == referencia, ct);
            if (existente is { Situacao: SituacaoPedidoApi.Aceito })
            {
                if (existente.HashCorpo != hash)
                    return RespostaApi.Erro(409, $"A referência \"{referencia}\" já foi usada em outro pedido com dados diferentes.");
                if (existente.NotaId is not { } notaId)
                    return RespostaApi.Erro(409, "Pedido com esta referência ainda em processamento. Consulte de novo em instantes.");
                return new RespostaApi(200, await NotaAsync(ctx, notaId, ct));
            }

            pedido = existente ?? new PedidoApiNfse { EmissorId = chave.EmissorId, Referencia = referencia };
            pedido.ChaveId = chave.Id;
            pedido.Corpo = corpo;
            pedido.HashCorpo = hash;
            pedido.RecebidoEm = DateTime.Now;
            pedido.Situacao = SituacaoPedidoApi.Aceito; // reserva a referência; vira Recusado se falhar abaixo
            pedido.Erro = null;
            pedido.TomadorDocumento = Utils.DocumentoFiscal.SomenteDigitos(req.Tomador?.Documento ?? "") is { Length: > 0 and <= 14 } d ? d : null;
            pedido.TomadorNome = req.Tomador?.Nome is { } nome ? DpsXmlBuilder.Limpar(nome, 300) : null;
            pedido.Valor = req.Valor;
            if (existente is null) ctx.PedidosApiNfse.Add(pedido);
            try { await ctx.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return RespostaApi.Erro(409, "Pedido com esta referência ainda em processamento. Consulte de novo em instantes.");
            }
        }

        try
        {
            var pedidoEmissao = await MontarPedidoAsync(chave, req, ct) with { ReferenciaExterna = JsonApi.ReferenciaNota(pedido.Id) };
            var nota = await notas.EmitirAsync(pedidoEmissao, Usuario(chave));
            await using var ctx = await contextFactory.CreateDbContextAsync(ct);
            await ctx.PedidosApiNfse.Where(p => p.Id == pedido.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.NotaId, nota.Id), CancellationToken.None);
            return new RespostaApi(202, await NotaAsync(ctx, nota.Id, ct));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            await using var ctx = await contextFactory.CreateDbContextAsync(CancellationToken.None);
            var erro = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
            await ctx.PedidosApiNfse.Where(p => p.Id == pedido.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Situacao, SituacaoPedidoApi.Recusado)
                .SetProperty(p => p.Erro, erro), CancellationToken.None);
            var linhas = ex.Message.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            return new RespostaApi(422, new ErroApi(linhas[0].TrimEnd(':'), linhas.Length > 1 ? linhas[1..].Select(l => l.TrimStart('•', ' ')).ToList() : null));
        }
    }

    private async Task<PedidoEmissao> MontarPedidoAsync(ChaveApiNfse chave, EmitirNotaApi req, CancellationToken ct)
    {
        if (req.Tomador is null) throw new InvalidOperationException("Informe o tomador (documento e nome).");
        if (req.Valor <= 0) throw new InvalidOperationException("O valor do serviço deve ser maior que zero.");
        if (req.Desconto < 0 || req.Desconto >= req.Valor) throw new InvalidOperationException("Desconto inválido.");

        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var servicos = await ctx.ServicosNfse.AsNoTracking().Where(s => s.EmissorId == chave.EmissorId && s.Ativo).ToListAsync(ct);
        ServicoNfse servico;
        if (req.ServicoId is { } sid)
            servico = servicos.FirstOrDefault(s => s.Id == sid)
                ?? throw new InvalidOperationException($"Serviço {sid} não existe ou está inativo neste CNPJ. Veja GET /v1/emissor.");
        else if (servicos.Count == 1)
            servico = servicos[0];
        else if (servicos.Count == 0)
            throw new InvalidOperationException("Nenhum serviço cadastrado para este CNPJ.");
        else
            throw new InvalidOperationException($"Este CNPJ tem {servicos.Count} serviços: informe \"servicoId\" (veja GET /v1/emissor).");

        var t = req.Tomador;
        var tomador = await cadastro.GarantirTomadorAsync(new Tomador
        {
            Documento = t.Documento ?? "", Nome = t.Nome ?? "", Email = t.Email, Telefone = t.Telefone, Cep = t.Cep,
            Logradouro = t.Logradouro, Numero = t.Numero, Complemento = t.Complemento, Bairro = t.Bairro,
            CodigoMunicipioIbge = t.CodigoMunicipioIbge, Uf = t.Uf,
        });

        var descricao = string.IsNullOrWhiteSpace(req.Descricao) ? servico.DescricaoPadrao : req.Descricao;
        if (string.IsNullOrWhiteSpace(descricao)) throw new InvalidOperationException("Informe a descrição do serviço.");
        var competencia = (req.Competencia ?? DateTime.Today).Date;
        return new PedidoEmissao(chave.EmissorId, servico.Id, tomador.Id, competencia, req.Valor, req.Desconto,
            req.IssRetido ?? servico.IssRetidoPadrao, descricao);
    }

    public async Task<RespostaApi> ConsultarAsync(ChaveApiNfse chave, int notaId, CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        if (!await ctx.NotasFiscaisServico.AnyAsync(n => n.Id == notaId && n.EmissorId == chave.EmissorId, ct))
            return RespostaApi.Erro(404, "Nota não encontrada neste CNPJ.");
        return new RespostaApi(200, await NotaAsync(ctx, notaId, ct));
    }

    public async Task<RespostaApi> ListarAsync(ChaveApiNfse chave, string? referencia, string? situacao, DateTime? desde,
        int pagina, int tamanho, CancellationToken ct = default)
    {
        pagina = Math.Max(1, pagina);
        tamanho = Math.Clamp(tamanho, 1, TamanhoMaximoPagina);
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var q = ctx.NotasFiscaisServico.AsNoTracking().Include(n => n.Tomador).Where(n => n.EmissorId == chave.EmissorId);
        if (!string.IsNullOrWhiteSpace(referencia))
        {
            var ids = await ctx.PedidosApiNfse.Where(p => p.EmissorId == chave.EmissorId && p.Referencia == referencia.Trim() && p.NotaId != null)
                .Select(p => p.NotaId!.Value).ToListAsync(ct);
            q = q.Where(n => ids.Contains(n.Id));
        }
        if (!string.IsNullOrWhiteSpace(situacao))
        {
            var status = Enum.GetValues<StatusNota>().Where(s => JsonApi.Situacao(s) == situacao.Trim().ToLowerInvariant()).ToList();
            if (status.Count == 0) return RespostaApi.Erro(400, $"Situação \"{situacao}\" desconhecida.");
            q = q.Where(n => n.Status == status[0]);
        }
        if (desde is { } d) q = q.Where(n => (n.AtualizadoEm ?? n.CriadoEm) >= d);

        var lista = await q.OrderByDescending(n => n.Id).Skip((pagina - 1) * tamanho).Take(tamanho + 1).ToListAsync(ct);
        var itens = await ParaApiAsync(ctx, lista.Take(tamanho).ToList(), chave.Emissor?.Cnpj, ct);
        return new RespostaApi(200, new PaginaApi<NotaApi>(itens, pagina, tamanho, lista.Count > tamanho));
    }

    public async Task<RespostaApi> CancelarAsync(ChaveApiNfse chave, int notaId, CancelarNotaApi? req, CancellationToken ct = default)
    {
        if (!chave.PermiteCancelar) return RespostaApi.Erro(403, "Esta chave não tem permissão para cancelar notas.");
        if (req is null || string.IsNullOrWhiteSpace(req.Codigo) || string.IsNullOrWhiteSpace(req.Motivo))
            return RespostaApi.Erro(400, "Informe \"codigo\" (1 = erro na emissão, 2 = serviço não prestado, 9 = outros) e \"motivo\".");
        if (req.Codigo is not ("1" or "2" or "9")) return RespostaApi.Erro(400, "Código de cancelamento deve ser 1, 2 ou 9.");
        if (req.Motivo.Trim().Length < 15) return RespostaApi.Erro(400, "O motivo precisa ter pelo menos 15 caracteres.");

        await using (var ctx = await contextFactory.CreateDbContextAsync(ct))
            if (!await ctx.NotasFiscaisServico.AnyAsync(n => n.Id == notaId && n.EmissorId == chave.EmissorId, ct))
                return RespostaApi.Erro(404, "Nota não encontrada neste CNPJ.");
        try
        {
            var evento = await notas.CancelarAsync(notaId, req.Codigo, req.Motivo, Usuario(chave), ct);
            await using var ctx = await contextFactory.CreateDbContextAsync(ct);
            return evento.Status == StatusEventoNfse.Registrado
                ? new RespostaApi(200, await NotaAsync(ctx, notaId, ct))
                : RespostaApi.Erro(422, $"A Sefin não registrou o cancelamento: {evento.CodigoErro} {evento.MensagemErro}".Trim());
        }
        catch (InvalidOperationException ex) { return RespostaApi.Erro(422, ex.Message); }
    }

    /// <summary>XML da NFS-e (ou da DPS, se ainda não autorizada).</summary>
    public async Task<(int Status, string? Xml, string? Erro)> XmlAsync(ChaveApiNfse chave, int notaId)
    {
        if (!await PertenceAsync(chave, notaId)) return (404, null, "Nota não encontrada neste CNPJ.");
        var (dps, nfse) = await notas.ObterXmlsAsync(notaId);
        return nfse is not null ? (200, nfse, null) : dps is not null ? (200, dps, null) : (404, null, "Nota ainda sem XML.");
    }

    public async Task<(int Status, byte[]? Pdf, string? Erro)> DanfseAsync(ChaveApiNfse chave, int notaId, CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var nota = await ctx.NotasFiscaisServico.AsNoTracking().Where(n => n.Id == notaId && n.EmissorId == chave.EmissorId)
            .Select(n => new { n.Status, n.NumeroNfse }).FirstOrDefaultAsync(ct);
        if (nota is null) return (404, null, "Nota não encontrada neste CNPJ.");
        if (nota.Status is not (StatusNota.Autorizada or StatusNota.Cancelada or StatusNota.Substituida))
            return (409, null, "A nota ainda não foi autorizada.");
        try { return (200, await notas.ObterDanfseAsync(notaId, ct), null); }
        catch (InvalidOperationException ex) { return (502, null, ex.Message); }
    }

    public async Task<EmissorApi> EmissorAsync(ChaveApiNfse chave, CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var emissor = await ctx.EmissoresNfse.AsNoTracking().FirstAsync(e => e.Id == chave.EmissorId, ct);
        var servicos = await ctx.ServicosNfse.AsNoTracking().Where(s => s.EmissorId == chave.EmissorId && s.Ativo)
            .OrderBy(s => s.Nome).Select(s => new ServicoApi(s.Id, s.Nome, s.CodigoTributacaoNacional)).ToListAsync(ct);
        var checklist = await emissores.GetChecklistAsync(chave.EmissorId, DateTime.Today);
        return new EmissorApi(emissor.Cnpj, emissor.RazaoSocial,
            emissor.Ambiente == AmbienteNfse.Producao ? "producao" : "homologacao", checklist.Liberado,
            checklist.Itens.Where(i => !i.Ok).Select(i => i.Descricao).ToList(), servicos);
    }

    /// <summary>Conferência API → nota → aviso: um pedido por linha, mais recentes primeiro.</summary>
    public async Task<List<LinhaConferenciaApi>> ConferirAsync(int? emissorId, DateTime? de, DateTime? ate, int limite = 2000)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.PedidosApiNfse.AsNoTracking().AsQueryable();
        if (emissorId is not null) q = q.Where(p => p.EmissorId == emissorId);
        if (de is { } d) q = q.Where(p => p.RecebidoEm >= d.Date);
        if (ate is { } a) q = q.Where(p => p.RecebidoEm < a.Date.AddDays(1));
        var linhas = await q.OrderByDescending(p => p.Id).Take(limite).Select(p => new
        {
            p.Id, p.RecebidoEm, Chave = p.Chave!.Nome, p.Referencia, p.TomadorNome, p.TomadorDocumento, p.Valor, p.Situacao, p.Erro,
            p.NotaId, Status = (StatusNota?)p.Nota!.Status, p.Nota.NumeroNfse, ValorNota = (decimal?)p.Nota.ValorServico,
        }).ToListAsync();

        var notaIds = linhas.Where(l => l.NotaId != null).Select(l => l.NotaId!.Value).ToList();
        var entregas = await ctx.EntregasWebhookNfse.AsNoTracking().Where(e => e.NotaId != null && notaIds.Contains(e.NotaId.Value))
            .Select(e => new { NotaId = e.NotaId!.Value, e.Id, e.Status }).ToListAsync();
        var porNota = entregas.GroupBy(e => e.NotaId).ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Id).ToList());

        return linhas.Select(l =>
        {
            var avisos = l.NotaId is { } nid && porNota.TryGetValue(nid, out var lst) ? lst : null;
            // O "pior" aviso manda: falhou > pendente > entregue.
            StatusEntregaWebhook? aviso = avisos is null ? null
                : avisos.Any(e => e.Status == StatusEntregaWebhook.Falhou) ? StatusEntregaWebhook.Falhou
                : avisos.Any(e => e.Status == StatusEntregaWebhook.Pendente) ? StatusEntregaWebhook.Pendente
                : StatusEntregaWebhook.Entregue;
            return new LinhaConferenciaApi(l.Id, l.RecebidoEm, l.Chave, l.Referencia, l.TomadorNome, l.TomadorDocumento, l.Valor,
                l.Situacao, l.Erro, l.NotaId, l.Status, l.NumeroNfse, l.ValorNota, aviso, avisos?.Count ?? 0);
        }).ToList();
    }

    private async Task<bool> PertenceAsync(ChaveApiNfse chave, int notaId)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.NotasFiscaisServico.AnyAsync(n => n.Id == notaId && n.EmissorId == chave.EmissorId);
    }

    internal static async Task<NotaApi> NotaAsync(AppDbContext ctx, int notaId, CancellationToken ct)
    {
        var nota = await ctx.NotasFiscaisServico.AsNoTracking().Include(n => n.Tomador).Include(n => n.Emissor)
            .FirstAsync(n => n.Id == notaId, ct);
        return (await ParaApiAsync(ctx, [nota], nota.Emissor!.Cnpj, ct))[0];
    }

    private static async Task<List<NotaApi>> ParaApiAsync(AppDbContext ctx, List<NotaFiscalServico> lista, string? cnpj, CancellationToken ct)
    {
        var pedidoIds = lista.Select(n => JsonApi.PedidoDaNota(n.ReferenciaExterna)).OfType<long>().ToList();
        var refs = await ctx.PedidosApiNfse.AsNoTracking().Where(p => pedidoIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Referencia, ct);
        if (cnpj is null && lista.Count > 0)
        {
            var emissorId = lista[0].EmissorId;
            cnpj = await ctx.EmissoresNfse.Where(e => e.Id == emissorId).Select(e => e.Cnpj).FirstAsync(ct);
        }
        return lista.Select(n => JsonApi.Nota(n, cnpj ?? "",
            JsonApi.PedidoDaNota(n.ReferenciaExterna) is { } pid && refs.TryGetValue(pid, out var r) ? r : null)).ToList();
    }
}
