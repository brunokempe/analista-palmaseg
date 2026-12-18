using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Dados digitados para emitir (ou corrigir) uma nota.</summary>
public record PedidoEmissao(
    int EmissorId,
    int ServicoId,
    int TomadorId,
    DateTime Competencia,
    decimal ValorServico,
    decimal DescontoIncondicionado,
    bool IssRetido,
    string Descricao,
    string? ReferenciaExterna = null);

/// <summary>
/// Ciclo de vida da NFS-e: enfileirar → transmitir (worker) → autorizada/rejeitada,
/// além de corrigir e reenviar, cancelar, substituir e baixar o DANFSe.
/// </summary>
public class NotaFiscalService(
    IDbContextFactory<AppDbContext> contextFactory,
    EmissorNfseService emissores,
    SefinClient sefin,
    ValidadorSchemaNfse validadorSchema,
    NfseOptions options,
    NfseFilaSinal sinal)
{
    /// <summary>Projeção para listas: tudo menos XMLs e PDF, para a consulta ficar leve.</summary>
    internal static readonly System.Linq.Expressions.Expression<Func<NotaFiscalServico, NotaFiscalServico>> ProjecaoLista =
        n => new NotaFiscalServico
        {
            Id = n.Id, EmissorId = n.EmissorId, ServicoId = n.ServicoId, Servico = n.Servico,
            TomadorId = n.TomadorId, Tomador = n.Tomador, SerieDps = n.SerieDps, NumeroDps = n.NumeroDps,
            IdDps = n.IdDps, Ambiente = n.Ambiente, Competencia = n.Competencia, DataEmissao = n.DataEmissao,
            ValorServico = n.ValorServico, DescontoIncondicionado = n.DescontoIncondicionado,
            AliquotaIss = n.AliquotaIss, ValorIss = n.ValorIss, IssRetido = n.IssRetido,
            AliquotaTributos = n.AliquotaTributos, TributosEstimados = n.TributosEstimados,
            ValorLiquido = n.ValorLiquido, Descricao = n.Descricao, Status = n.Status,
            ChaveAcesso = n.ChaveAcesso, NumeroNfse = n.NumeroNfse, DataAutorizacao = n.DataAutorizacao,
            CodigoRejeicao = n.CodigoRejeicao, MensagemRejeicao = n.MensagemRejeicao, Alertas = n.Alertas,
            Tentativas = n.Tentativas, ProximaTentativaEm = n.ProximaTentativaEm,
            NotaSubstituidaId = n.NotaSubstituidaId, CodigoMotivoSubstituicao = n.CodigoMotivoSubstituicao,
            MotivoSubstituicao = n.MotivoSubstituicao, ReferenciaExterna = n.ReferenciaExterna,
            EmitidaPor = n.EmitidaPor, CriadoEm = n.CriadoEm, AtualizadoEm = n.AtualizadoEm,
            RecebidoEm = n.RecebidoEm, ValorRecebido = n.ValorRecebido, RecebimentoOrigem = n.RecebimentoOrigem,
            RecebimentoObservacao = n.RecebimentoObservacao, RecebimentoPor = n.RecebimentoPor,
        };

    // ── Teste de conexão ──────────────────────────────────────────────

    /// <summary>Número de DPS usado só no teste de conexão (nunca é emitido).</summary>
    public const long NumeroDpsTeste = 999_999_999_999_999;

    /// <summary>Testa certificado + acesso à Sefin do ambiente do emissor, sem emitir nada.</summary>
    public async Task<TesteConexaoSefin> TestarConexaoSefinAsync(int emissorId, CancellationToken ct = default)
    {
        var emissor = (await emissores.GetTodosAsync()).FirstOrDefault(e => e.Id == emissorId)
                      ?? throw new InvalidOperationException("Emissor não encontrado.");
        using var certificado = await emissores.AbrirCertificadoAsync(emissorId, ct);
        var id = DpsXmlBuilder.MontarIdDps(emissor.CodigoMunicipioIbge, emissor.Cnpj, emissor.SerieDps, NumeroDpsTeste);
        return await sefin.TestarConexaoAsync(id, emissor.Ambiente, certificado, ct);
    }

    // ── Consulta ──────────────────────────────────────────────────────

    public async Task<List<NotaFiscalServico>> GetRecentesAsync(int? emissorId = null, int limite = 100)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.NotasFiscaisServico.AsNoTracking()
            .Include(n => n.Tomador).Include(n => n.Servico).AsQueryable();
        if (emissorId is not null) q = q.Where(n => n.EmissorId == emissorId);
        return await q.OrderByDescending(n => n.Id).Take(limite).Select(ProjecaoLista)
            .ToListAsync();
    }

    public async Task<NotaFiscalServico?> GetAsync(int id)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.NotasFiscaisServico.AsNoTracking()
            .Include(n => n.Emissor).Include(n => n.Servico).Include(n => n.Tomador).Include(n => n.Eventos)
            .FirstOrDefaultAsync(n => n.Id == id);
    }

    // ── Emissão ───────────────────────────────────────────────────────

    /// <summary>Valida, calcula valores pela alíquota do mês, reserva o número da DPS e põe na fila.</summary>
    public Task<NotaFiscalServico> EmitirAsync(PedidoEmissao pedido, string? usuario) =>
        SalvarEEnfileirarAsync(null, pedido, usuario, substituida: null);

    /// <summary>"Corrigir e reenviar": altera uma nota rejeitada/com erro e devolve à fila com o mesmo número de DPS.</summary>
    public async Task<NotaFiscalServico> CorrigirEReenviarAsync(int notaId, PedidoEmissao pedido, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var nota = await ctx.NotasFiscaisServico.AsNoTracking().FirstOrDefaultAsync(n => n.Id == notaId)
            ?? throw new InvalidOperationException("Nota não encontrada.");
        if (nota.Status is not (StatusNota.Rejeitada or StatusNota.Erro or StatusNota.Rascunho))
            throw new InvalidOperationException("Só notas rejeitadas ou com erro podem ser corrigidas.");
        if (nota.EmissorId != pedido.EmissorId)
            throw new InvalidOperationException("Não é possível trocar o emissor de uma nota já numerada.");
        return await SalvarEEnfileirarAsync(notaId, pedido, usuario, substituida: null);
    }

    /// <summary>Emite uma nota substituta; quando autorizada, a original passa a "Substituída".</summary>
    public async Task<NotaFiscalServico> SubstituirAsync(int notaOriginalId, PedidoEmissao pedido,
        string codigoMotivo, string? motivo, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var original = await ctx.NotasFiscaisServico.AsNoTracking().FirstOrDefaultAsync(n => n.Id == notaOriginalId)
            ?? throw new InvalidOperationException("Nota original não encontrada.");
        if (original.Status != StatusNota.Autorizada || original.ChaveAcesso is null)
            throw new InvalidOperationException("Só uma nota autorizada pode ser substituída.");
        if (original.EmissorId != pedido.EmissorId)
            throw new InvalidOperationException("A substituta deve ser do mesmo emissor.");
        if (await ctx.NotasFiscaisServico.AnyAsync(n => n.NotaSubstituidaId == notaOriginalId &&
                n.Status != StatusNota.Rejeitada && n.Status != StatusNota.Erro))
            throw new InvalidOperationException("Já existe uma substituição em andamento para esta nota.");

        // Valida o motivo já aqui (E0078) para não descobrir só na fila.
        DpsXmlBuilder.ValidarRegras(
            new NotaFiscalServico { ValorServico = pedido.ValorServico, DescontoIncondicionado = pedido.DescontoIncondicionado,
                Descricao = pedido.Descricao, Competencia = pedido.Competencia, SerieDps = "1" },
            new DpsXmlBuilder.DadosSubstituicao(original.ChaveAcesso, codigoMotivo, motivo));

        return await SalvarEEnfileirarAsync(null, pedido, usuario, (original.Id, codigoMotivo, motivo));
    }

    private async Task<NotaFiscalServico> SalvarEEnfileirarAsync(int? notaId, PedidoEmissao p, string? usuario,
        (int Id, string Codigo, string? Motivo)? substituida)
    {
        var checklist = await emissores.GetChecklistAsync(p.EmissorId, p.Competencia);
        if (!checklist.Liberado)
            throw new InvalidOperationException("Emissão bloqueada:" + Environment.NewLine +
                string.Join(Environment.NewLine, checklist.Itens.Where(i => !i.Ok).Select(i => $"• {i.Descricao}{(i.Detalhe is null ? "" : $": {i.Detalhe}")}")));

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var emissor = await ctx.EmissoresNfse.AsNoTracking().FirstAsync(e => e.Id == p.EmissorId);
        var servico = await ctx.ServicosNfse.AsNoTracking().FirstOrDefaultAsync(s => s.Id == p.ServicoId && s.EmissorId == p.EmissorId)
            ?? throw new InvalidOperationException("Serviço não pertence ao emissor selecionado.");
        var tomador = await ctx.Tomadores.AsNoTracking().FirstOrDefaultAsync(t => t.Id == p.TomadorId)
                      ?? throw new InvalidOperationException("Tomador não encontrado.");
        if (p.IssRetido && DpsXmlBuilder.FaltasEnderecoRetencao(tomador) is { } faltas)
            throw new InvalidOperationException(faltas);
        var aliquota = await ctx.AliquotasMensais.AsNoTracking().FirstAsync(a =>
            a.EmissorId == p.EmissorId && a.Ano == p.Competencia.Year && a.Mes == p.Competencia.Month);

        var nota = notaId is null
            ? new NotaFiscalServico { CriadoEm = DateTime.Now }
            : await ctx.NotasFiscaisServico.FirstAsync(n => n.Id == notaId);

        nota.EmissorId = p.EmissorId;
        nota.ServicoId = servico.Id;
        nota.TomadorId = p.TomadorId;
        nota.Competencia = p.Competencia.Date;
        nota.ValorServico = NfseRegras.Arredondar(p.ValorServico);
        nota.DescontoIncondicionado = NfseRegras.Arredondar(p.DescontoIncondicionado);
        nota.IssRetido = p.IssRetido;
        nota.Descricao = DpsXmlBuilder.Limpar(p.Descricao, 2000);
        nota.ReferenciaExterna = p.ReferenciaExterna ?? nota.ReferenciaExterna;
        nota.AliquotaIss = aliquota.AliquotaIss;
        nota.AliquotaTributos = aliquota.AliquotaTributosSimples;
        nota.ValorIss = NfseRegras.ValorIss(nota.ValorServico, nota.DescontoIncondicionado, nota.AliquotaIss);
        nota.TributosEstimados = NfseRegras.TributosEstimados(nota.ValorServico, nota.DescontoIncondicionado, nota.AliquotaTributos);
        nota.ValorLiquido = NfseRegras.ValorLiquido(nota.ValorServico, nota.DescontoIncondicionado, nota.ValorIss, nota.IssRetido);
        nota.Ambiente = emissor.Ambiente;
        nota.SerieDps = emissor.SerieDps;
        if (substituida is { } s)
        {
            nota.NotaSubstituidaId = s.Id;
            nota.CodigoMotivoSubstituicao = s.Codigo;
            nota.MotivoSubstituicao = s.Motivo?.Trim();
        }

        DpsXmlBuilder.ValidarRegras(nota, null);

        await using var tx = await ctx.Database.BeginTransactionAsync();
        if (nota.NumeroDps is null)
        {
            nota.NumeroDps = await ReservarNumeroAsync(ctx, emissor.Id);
            nota.IdDps = DpsXmlBuilder.MontarIdDps(emissor.CodigoMunicipioIbge, emissor.Cnpj, nota.SerieDps, nota.NumeroDps.Value);
        }
        nota.Status = StatusNota.NaFila;
        nota.Tentativas = 0;
        nota.ProximaTentativaEm = null;
        nota.TransmitindoDesde = null;
        nota.CodigoRejeicao = null;
        nota.MensagemRejeicao = null;
        nota.EmitidaPor = usuario;
        nota.AtualizadoEm = DateTime.Now;
        if (nota.Id == 0) ctx.NotasFiscaisServico.Add(nota);
        var (acao, prefixo) = notaId is not null ? (AcaoAuditoriaNfse.NotaCorrigida, "Corrigida e reenviada")
            : substituida is not null ? (AcaoAuditoriaNfse.SubstitutaEnviada, $"Substituta da nota #{substituida.Value.Id}")
            : (AcaoAuditoriaNfse.NotaEnviada, "Enviada para emissão");
        Auditoria.Registrar(ctx, acao, usuario,
            $"{prefixo}: DPS {nota.SerieDps}/{nota.NumeroDps}, {Auditoria.Moeda(nota.ValorServico)}, " +
            $"tomador {tomador.Nome} ({Auditoria.Cnpj(tomador.Documento)}), competência {nota.Competencia:MM/yyyy}" +
            (nota.ReferenciaExterna is null ? "." : $", origem {nota.ReferenciaExterna}."),
            nota: nota);
        await ctx.SaveChangesAsync();
        await tx.CommitAsync();

        sinal.Avisar();
        return nota;
    }

    /// <summary>Reserva o próximo número da série de forma atômica (várias estações no mesmo banco).</summary>
    /// <remarks>ToListAsync (e não SingleAsync) para o EF não embrulhar o UPDATE num subselect.</remarks>
    private static async Task<long> ReservarNumeroAsync(AppDbContext ctx, int emissorId) =>
        (await ctx.Database.SqlQuery<long>($"""
            UPDATE "EmissoresNfse" SET "ProximoNumeroDps" = "ProximoNumeroDps" + 1
            WHERE "Id" = {emissorId}
            RETURNING "ProximoNumeroDps" - 1 AS "Value"
            """).ToListAsync()).Single();

    // ── Fila (chamado pelo worker) ────────────────────────────────────

    /// <summary>Devolve à fila notas presas em "Transmitindo" (estação caiu no meio do envio).</summary>
    public async Task<int> RecuperarTravadasAsync(CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var limite = Timestamp(Agora().Subtract(NfseRegras.TimeoutTransmissao));
        return await ctx.Database.ExecuteSqlAsync($"""
            UPDATE "NotasFiscaisServico" SET "Status" = {(int)StatusNota.NaFila}, "ProximaTentativaEm" = NULL
            WHERE "Status" = {(int)StatusNota.Transmitindo} AND "TransmitindoDesde" < {limite}
            """, ct);
    }

    /// <summary>Pega a próxima nota da fila (sem disputar com outras estações) e transmite. Retorna false se a fila está vazia.</summary>
    public async Task<bool> ProcessarProximaAsync(CancellationToken ct = default)
    {
        int? id;
        await using (var ctx = await contextFactory.CreateDbContextAsync(ct))
        {
            var agora = Timestamp(Agora());
            id = (await ctx.Database.SqlQuery<int>($"""
                UPDATE "NotasFiscaisServico"
                SET "Status" = {(int)StatusNota.Transmitindo}, "TransmitindoDesde" = {agora}, "Tentativas" = "Tentativas" + 1
                WHERE "Id" = (
                    SELECT "Id" FROM "NotasFiscaisServico"
                    WHERE "Status" = {(int)StatusNota.NaFila} AND ("ProximaTentativaEm" IS NULL OR "ProximaTentativaEm" <= {agora})
                    ORDER BY "Id" FOR UPDATE SKIP LOCKED LIMIT 1)
                RETURNING "Id" AS "Value"
                """).ToListAsync(ct)).Cast<int?>().FirstOrDefault();
        }
        if (id is null) return false;
        await TransmitirAsync(id.Value, ct);
        return true;
    }

    private async Task TransmitirAsync(int id, CancellationToken ct)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var nota = await ctx.NotasFiscaisServico
            .Include(n => n.Emissor).Include(n => n.Servico).Include(n => n.Tomador)
            .FirstAsync(n => n.Id == id, ct);

        try
        {
            using var cert = await emissores.AbrirCertificadoAsync(nota.EmissorId, ct);

            // Retentativa: a tentativa anterior pode ter chegado à Sefin. Consulta antes de reenviar.
            if (nota.Tentativas > 1 && nota.IdDps is not null)
            {
                var (res, chave, _) = await sefin.ConsultarDpsAsync(nota.IdDps, nota.Ambiente, cert, ct);
                if (res == ResultadoSefin.Sucesso && chave is not null)
                {
                    var consulta = await sefin.ConsultarNfseAsync(chave, nota.Ambiente, cert, ct);
                    if (consulta.Resultado == ResultadoSefin.Sucesso)
                    {
                        await MarcarAutorizadaAsync(ctx, nota, chave, consulta.XmlNfse!, null, cert, ct);
                        return;
                    }
                }
            }

            DpsXmlBuilder.DadosSubstituicao? subst = null;
            if (nota.NotaSubstituidaId is { } origId)
            {
                var chaveOrig = await ctx.NotasFiscaisServico.Where(n => n.Id == origId).Select(n => n.ChaveAcesso).FirstAsync(ct)
                    ?? throw new InvalidOperationException("Nota substituída sem chave de acesso.");
                subst = new(chaveOrig, nota.CodigoMotivoSubstituicao ?? "99", nota.MotivoSubstituicao);
            }

            var dataEmissao = DateTimeOffset.Now.AddMinutes(-1); // a Sefin recusa dhEmi no futuro (relógio da estação)
            var doc = DpsXmlBuilder.MontarDps(nota, options.VersaoAplicativo, dataEmissao, subst);
            AssinaturaXml.Assinar(doc, cert);
            var errosXsd = validadorSchema.Validar(doc);
            if (errosXsd.Count > 0)
            {
                Rejeitar(nota, "XSD", string.Join(Environment.NewLine, errosXsd));
                await WebhooksNfse.EnfileirarAsync(ctx, nota, ct);
                await ctx.SaveChangesAsync(ct);
                return;
            }

            nota.XmlDps = AssinaturaXml.ParaTexto(doc);
            nota.DataEmissao = dataEmissao.DateTime;
            await ctx.SaveChangesAsync(ct);

            var resp = await sefin.EmitirAsync(nota.XmlDps, nota.Ambiente, cert, ct);
            switch (resp.Resultado)
            {
                case ResultadoSefin.Sucesso:
                    await MarcarAutorizadaAsync(ctx, nota, resp.ChaveAcesso!, resp.XmlNfse!, resp.Alertas, cert, ct);
                    return;
                case ResultadoSefin.Rejeitado:
                    Rejeitar(nota, resp.Erros?.FirstOrDefault()?.Codigo, resp.Mensagem);
                    break;
                default:
                    Reagendar(nota, resp.Mensagem);
                    break;
            }
        }
        catch (InvalidOperationException ex)
        {
            // Problema de dados/configuração detectado localmente: não adianta repetir.
            Rejeitar(nota, "LOCAL", ex.Message);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Reagendar(nota, ex.Message);
        }

        nota.TransmitindoDesde = null;
        nota.AtualizadoEm = DateTime.Now;
        await WebhooksNfse.EnfileirarAsync(ctx, nota, CancellationToken.None); // só avisa se virou rejeitada/erro
        await ctx.SaveChangesAsync(CancellationToken.None);
    }

    private async Task MarcarAutorizadaAsync(AppDbContext ctx, NotaFiscalServico nota, string chave, string xmlNfse,
        IReadOnlyList<ErroSefin>? alertas, System.Security.Cryptography.X509Certificates.X509Certificate2 cert, CancellationToken ct)
    {
        var dados = SefinClient.LerDadosNfse(xmlNfse);
        nota.Status = StatusNota.Autorizada;
        nota.ChaveAcesso = chave;
        nota.XmlNfse = xmlNfse;
        nota.NumeroNfse = dados.Numero;
        nota.DataAutorizacao = dados.DataProcessamento?.LocalDateTime ?? DateTime.Now;
        nota.CodigoRejeicao = null;
        nota.MensagemRejeicao = null;
        nota.Alertas = alertas is { Count: > 0 } ? string.Join(Environment.NewLine, alertas) : null;
        nota.TransmitindoDesde = null;
        nota.ProximaTentativaEm = null;
        nota.AtualizadoEm = DateTime.Now;

        if (nota.NotaSubstituidaId is { } origId)
        {
            var original = await ctx.NotasFiscaisServico.FirstAsync(n => n.Id == origId, ct);
            original.Status = StatusNota.Substituida;
            original.AtualizadoEm = DateTime.Now;
            ctx.EventosNfse.Add(new EventoNfse
            {
                NotaId = origId,
                Tipo = TipoEventoNfse.CancelamentoPorSubstituicao,
                CodigoMotivo = nota.CodigoMotivoSubstituicao ?? "99",
                Motivo = $"Substituída pela NFS-e {chave}",
                Status = StatusEventoNfse.Registrado,
                RegistradoEm = DateTime.Now,
                SolicitadoPor = nota.EmitidaPor,
            });
            await WebhooksNfse.EnfileirarAsync(ctx, original, CancellationToken.None);
        }
        await WebhooksNfse.EnfileirarAsync(ctx, nota, CancellationToken.None);
        await ctx.SaveChangesAsync(CancellationToken.None);
    }

    private static void Rejeitar(NotaFiscalServico nota, string? codigo, string? mensagem)
    {
        nota.Status = StatusNota.Rejeitada;
        nota.CodigoRejeicao = codigo;
        nota.MensagemRejeicao = mensagem;
        nota.ProximaTentativaEm = null;
    }

    private static void Reagendar(NotaFiscalServico nota, string? mensagem)
    {
        nota.MensagemRejeicao = mensagem;
        if (nota.Tentativas >= NfseRegras.MaxTentativas)
        {
            nota.Status = StatusNota.Erro;
            nota.ProximaTentativaEm = null;
        }
        else
        {
            nota.Status = StatusNota.NaFila;
            nota.ProximaTentativaEm = DateTime.Now.Add(NfseRegras.Backoff(nota.Tentativas));
        }
    }

    // ── Cancelamento ──────────────────────────────────────────────────

    public async Task<EventoNfse> CancelarAsync(int notaId, string codigoMotivo, string motivo, string? usuario,
        CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var nota = await ctx.NotasFiscaisServico.Include(n => n.Emissor).Include(n => n.Eventos)
            .FirstOrDefaultAsync(n => n.Id == notaId, ct)
            ?? throw new InvalidOperationException("Nota não encontrada.");
        if (nota.Status != StatusNota.Autorizada || nota.ChaveAcesso is null)
            throw new InvalidOperationException("Só notas autorizadas podem ser canceladas.");

        var numeroPedido = nota.Eventos.Where(e => e.Tipo == TipoEventoNfse.Cancelamento)
            .Select(e => e.NumeroPedido).DefaultIfEmpty(0).Max() + 1;
        var doc = DpsXmlBuilder.MontarPedidoCancelamento(nota.ChaveAcesso, nota.Ambiente, nota.Emissor!.Cnpj,
            numeroPedido, codigoMotivo, motivo, options.VersaoAplicativo, DateTimeOffset.Now.AddMinutes(-1));

        var evento = new EventoNfse
        {
            NotaId = nota.Id,
            Tipo = TipoEventoNfse.Cancelamento,
            NumeroPedido = numeroPedido,
            CodigoMotivo = codigoMotivo,
            Motivo = motivo.Trim(),
            SolicitadoPor = usuario,
        };
        ctx.EventosNfse.Add(evento);

        using var cert = await emissores.AbrirCertificadoAsync(nota.EmissorId, ct);
        AssinaturaXml.Assinar(doc, cert);
        var errosXsd = validadorSchema.Validar(doc);
        if (errosXsd.Count > 0)
            throw new InvalidOperationException("Pedido de cancelamento inválido:" + Environment.NewLine + string.Join(Environment.NewLine, errosXsd));
        evento.XmlPedido = AssinaturaXml.ParaTexto(doc);
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.CancelamentoPedido, usuario,
            $"Cancelamento pedido da NFS-e {nota.NumeroNfse} (motivo {codigoMotivo}: {motivo.Trim()}).", nota: nota);
        await ctx.SaveChangesAsync(ct);

        var resp = await sefin.RegistrarEventoAsync(nota.ChaveAcesso, evento.XmlPedido, nota.Ambiente, cert, ct);
        switch (resp.Resultado)
        {
            case ResultadoSefin.Sucesso:
                evento.Status = StatusEventoNfse.Registrado;
                evento.XmlRetorno = resp.XmlEvento;
                evento.RegistradoEm = DateTime.Now;
                nota.Status = StatusNota.Cancelada;
                nota.AtualizadoEm = DateTime.Now;
                break;
            case ResultadoSefin.Rejeitado:
                evento.Status = StatusEventoNfse.Rejeitado;
                evento.CodigoErro = resp.Erros?.FirstOrDefault()?.Codigo;
                evento.MensagemErro = resp.Mensagem;
                break;
            default:
                evento.Status = StatusEventoNfse.Erro;
                evento.MensagemErro = resp.Mensagem;
                break;
        }
        Auditoria.Registrar(ctx,
            evento.Status == StatusEventoNfse.Registrado ? AcaoAuditoriaNfse.NotaCancelada : AcaoAuditoriaNfse.CancelamentoRecusado,
            usuario,
            evento.Status == StatusEventoNfse.Registrado
                ? $"NFS-e {nota.NumeroNfse} cancelada na Sefin."
                : $"Cancelamento da NFS-e {nota.NumeroNfse} não registrado: {evento.CodigoErro} {evento.MensagemErro}".Trim(),
            nota: nota);
        if (nota.Status == StatusNota.Cancelada) await WebhooksNfse.EnfileirarAsync(ctx, nota, CancellationToken.None);
        await ctx.SaveChangesAsync(CancellationToken.None);
        return evento;
    }

    // ── DANFSe e XML ──────────────────────────────────────────────────

    /// <summary>
    /// Gera o DANFSe a partir do XML autorizado (NT 008: a API de DANFSe do ADN foi suspensa em 03/08/2026).
    /// Não guarda o PDF: a marca d'água depende da situação atual (cancelada/substituída).
    /// </summary>
    public async Task<byte[]> ObterDanfseAsync(int notaId, CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var nota = await ctx.NotasFiscaisServico.AsNoTracking().Where(n => n.Id == notaId)
                       .Select(n => new { n.XmlNfse, n.Status }).FirstOrDefaultAsync(ct)
                   ?? throw new InvalidOperationException("Nota não encontrada.");
        if (nota.XmlNfse is null) throw new InvalidOperationException("A nota ainda não foi autorizada.");

        var municipios = await NomesMunicipiosAsync(ctx, ct);
        return GeradorDanfse.Gerar(nota.XmlNfse, nota.Status, c => municipios.GetValueOrDefault(c));
    }

    /// <summary>Nomes de municípios já conhecidos no cadastro (o XML da NFS-e só traz o código IBGE do tomador).</summary>
    public static async Task<Dictionary<string, string>> NomesMunicipiosAsync(AppDbContext ctx, CancellationToken ct = default)
    {
        var lista = await ctx.Tomadores.AsNoTracking()
            .Where(t => t.CodigoMunicipioIbge != null && t.Municipio != null)
            .Select(t => new { t.CodigoMunicipioIbge, t.Municipio })
            .Concat(ctx.EmissoresNfse.AsNoTracking()
                .Where(e => e.Municipio != null)
                .Select(e => new { CodigoMunicipioIbge = (string?)e.CodigoMunicipioIbge, e.Municipio }))
            .ToListAsync(ct);
        var mapa = new Dictionary<string, string>();
        foreach (var m in lista) mapa.TryAdd(m.CodigoMunicipioIbge!, m.Municipio!);
        return mapa;
    }

    public async Task<(string? XmlDps, string? XmlNfse)> ObterXmlsAsync(int notaId)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var x = await ctx.NotasFiscaisServico.Where(n => n.Id == notaId)
            .Select(n => new { n.XmlDps, n.XmlNfse }).FirstOrDefaultAsync();
        return (x?.XmlDps, x?.XmlNfse);
    }

    private static DateTime Agora() => DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified);

    /// <summary>No SQL puro o EF tipa DateTime como timestamptz; as colunas são "timestamp without time zone".</summary>
    private static NpgsqlParameter Timestamp(DateTime valor) =>
        new() { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Timestamp, Value = valor };
}
