using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Utils;
using Microsoft.EntityFrameworkCore;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Filtros da lista de notas. Competência é comparada por mês (dia ignorado).</summary>
public record FiltroNotas(
    int? EmissorId = null,
    DateTime? CompetenciaDe = null,
    DateTime? CompetenciaAte = null,
    IReadOnlyCollection<StatusNota>? Status = null,
    string? Busca = null,
    int Limite = 2000);

public record ResumoMes(
    int Ano, int Mes,
    int QtdeAutorizadas, decimal ValorAutorizado,
    decimal IssAPagar, decimal IssRetido, decimal TributosEstimados,
    int QtdeCanceladas, decimal ValorCancelado)
{
    public decimal TicketMedio => QtdeAutorizadas == 0 ? 0 : Math.Round(ValorAutorizado / QtdeAutorizadas, 2);
}

public record PontoMensal(int Ano, int Mes, int Qtde, decimal Valor)
{
    public string Rotulo => $"{Mes:00}/{Ano % 100:00}";
}

public record SituacaoFila(int NaFila, int Transmitindo, int EmRetentativa, DateTime? MaisAntigaDesde, string? ErroWorker);

public enum GravidadePendencia { Aviso = 1, Atencao = 2, Bloqueio = 3 }

public enum TipoPendencia
{
    NotaRejeitada, NotaComErro, CancelamentoFalhou, FilaParada,
    CertificadoAusente, CertificadoVencido, CertificadoVencendo,
    AliquotaAusente, AliquotaProximoMesAusente, SemServico,
}

/// <summary>Item de "Precisa de você": algo que só uma pessoa resolve.</summary>
public record PendenciaNfse(
    TipoPendencia Tipo, GravidadePendencia Gravidade, string Titulo, string Detalhe,
    int? NotaId = null, int? EmissorId = null, string? Dica = null);

public record PainelNfse(
    ResumoMes MesAtual, ResumoMes MesAnterior,
    IReadOnlyList<PontoMensal> Ultimos12Meses,
    SituacaoFila Fila,
    IReadOnlyList<PendenciaNfse> Pendencias);

/// <summary>Consultas de leitura: lista com filtros e os indicadores da visão geral.</summary>
public class ConsultaNfseService(IDbContextFactory<AppDbContext> contextFactory)
{
    /// <summary>Notas paradas na fila há mais que isso entram em "Precisa de você".</summary>
    public static readonly TimeSpan FilaParadaApos = TimeSpan.FromMinutes(30);

    /// <summary>A partir deste dia do mês, avisa se falta a alíquota do mês seguinte.</summary>
    public const int DiaAvisoAliquotaProximoMes = 25;

    // ── Lista ─────────────────────────────────────────────────────────

    public async Task<List<NotaFiscalServico>> BuscarAsync(FiltroNotas filtro)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.NotasFiscaisServico.AsNoTracking()
            .Include(n => n.Tomador).Include(n => n.Servico).AsQueryable();

        if (filtro.EmissorId is { } emissorId) q = q.Where(n => n.EmissorId == emissorId);
        if (filtro.CompetenciaDe is { } de)
        {
            var ini = new DateTime(de.Year, de.Month, 1);
            q = q.Where(n => n.Competencia >= ini);
        }
        if (filtro.CompetenciaAte is { } ate)
        {
            var fim = new DateTime(ate.Year, ate.Month, 1).AddMonths(1);
            q = q.Where(n => n.Competencia < fim);
        }
        if (filtro.Status is { Count: > 0 } status)
        {
            var lista = status.ToList();
            q = q.Where(n => lista.Contains(n.Status));
        }
        if (!string.IsNullOrWhiteSpace(filtro.Busca))
        {
            var termo = filtro.Busca.Trim();
            var digitos = DocumentoFiscal.SomenteDigitos(termo);
            if (digitos.Length > 0 && digitos.Length == termo.Replace(".", "").Replace("-", "").Replace("/", "").Length)
            {
                // Só números: documento do tomador, nº da NFS-e, nº da DPS ou chave de acesso.
                long.TryParse(digitos.Length <= 15 ? digitos : "", out var numero);
                q = q.Where(n => n.Tomador!.Documento.Contains(digitos)
                                 || n.NumeroNfse == digitos
                                 || (numero > 0 && n.NumeroDps == numero)
                                 || (n.ChaveAcesso != null && n.ChaveAcesso.Contains(digitos)));
            }
            else
            {
                q = q.Where(n => EF.Functions.ILike(n.Tomador!.Nome, $"%{termo}%")
                                 || EF.Functions.ILike(n.Descricao, $"%{termo}%")
                                 || (n.ReferenciaExterna != null && EF.Functions.ILike(n.ReferenciaExterna, $"%{termo}%")));
            }
        }

        return await q.OrderByDescending(n => n.Competencia).ThenByDescending(n => n.Id)
            .Take(filtro.Limite).Select(NotaFiscalService.ProjecaoLista).ToListAsync();
    }

    // ── Visão geral ───────────────────────────────────────────────────

    public async Task<PainelNfse> GetPainelAsync(int? emissorId, DateTime referencia, DateTime? agora = null)
    {
        var momento = agora ?? DateTime.Now;
        var mes = new DateTime(referencia.Year, referencia.Month, 1);
        var inicio12 = mes.AddMonths(-11);
        var fim = mes.AddMonths(1);

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var notas = ctx.NotasFiscaisServico.AsNoTracking();
        if (emissorId is not null) notas = notas.Where(n => n.EmissorId == emissorId);

        // Agregado por mês e situação: poucas linhas, somadas em memória.
        var linhas = await notas
            .Where(n => n.Competencia >= inicio12.AddMonths(-1) && n.Competencia < fim
                        && (n.Status == StatusNota.Autorizada || n.Status == StatusNota.Cancelada))
            .GroupBy(n => new { n.Competencia.Year, n.Competencia.Month, n.Status, n.IssRetido })
            .Select(g => new
            {
                g.Key.Year, g.Key.Month, g.Key.Status, g.Key.IssRetido,
                Qtde = g.Count(),
                Valor = g.Sum(n => n.ValorServico),
                Iss = g.Sum(n => n.ValorIss),
                Tributos = g.Sum(n => n.TributosEstimados),
            })
            .ToListAsync();

        ResumoMes Resumo(DateTime m)
        {
            var doMes = linhas.Where(l => l.Year == m.Year && l.Month == m.Month).ToList();
            var aut = doMes.Where(l => l.Status == StatusNota.Autorizada).ToList();
            var canc = doMes.Where(l => l.Status == StatusNota.Cancelada).ToList();
            return new ResumoMes(m.Year, m.Month,
                aut.Sum(l => l.Qtde), aut.Sum(l => l.Valor),
                aut.Where(l => !l.IssRetido).Sum(l => l.Iss), aut.Where(l => l.IssRetido).Sum(l => l.Iss),
                aut.Sum(l => l.Tributos),
                canc.Sum(l => l.Qtde), canc.Sum(l => l.Valor));
        }

        var serie = Enumerable.Range(0, 12).Select(i => inicio12.AddMonths(i)).Select(m =>
        {
            var aut = linhas.Where(l => l.Year == m.Year && l.Month == m.Month && l.Status == StatusNota.Autorizada).ToList();
            return new PontoMensal(m.Year, m.Month, aut.Sum(l => l.Qtde), aut.Sum(l => l.Valor));
        }).ToList();

        // Fila
        var pendentes = await notas
            .Where(n => n.Status == StatusNota.NaFila || n.Status == StatusNota.Transmitindo)
            .Select(n => new { n.Status, n.Tentativas, n.CriadoEm })
            .ToListAsync();
        var fila = new SituacaoFila(
            pendentes.Count(p => p.Status == StatusNota.NaFila),
            pendentes.Count(p => p.Status == StatusNota.Transmitindo),
            pendentes.Count(p => p.Status == StatusNota.NaFila && p.Tentativas > 0),
            pendentes.Count == 0 ? null : pendentes.Min(p => p.CriadoEm),
            NfseFilaWorker.UltimoErro);

        var pendencias = new List<PendenciaNfse>();
        await PendenciasDeNotasAsync(ctx, notas, pendencias);
        if (fila.MaisAntigaDesde is { } desde && momento - desde > FilaParadaApos)
        {
            var paradas = pendentes.Count(p => momento - p.CriadoEm > FilaParadaApos);
            pendencias.Add(new PendenciaNfse(TipoPendencia.FilaParada, GravidadePendencia.Atencao,
                $"{paradas} nota(s) aguardando há mais de {FilaParadaApos.TotalMinutes:0} min",
                fila.ErroWorker ?? "A Sefin pode estar fora do ar; o sistema tenta de novo sozinho.",
                Dica: "Confira se alguma estação com o gestor aberto está processando a fila e se há internet."));
        }
        await PendenciasDeEmissoresAsync(ctx, emissorId, momento, pendencias);

        return new PainelNfse(Resumo(mes), Resumo(mes.AddMonths(-1)), serie, fila,
            pendencias.OrderByDescending(p => p.Gravidade).ToList());
    }

    private static async Task PendenciasDeNotasAsync(AppDbContext ctx, IQueryable<NotaFiscalServico> notas,
        List<PendenciaNfse> pendencias)
    {
        var problemas = await notas
            .Where(n => n.Status == StatusNota.Rejeitada || n.Status == StatusNota.Erro)
            .OrderByDescending(n => n.AtualizadoEm ?? n.CriadoEm).Take(50)
            .Select(n => new { n.Id, n.Status, n.SerieDps, n.NumeroDps, n.ValorServico, Tomador = n.Tomador!.Nome,
                n.CodigoRejeicao, n.MensagemRejeicao })
            .ToListAsync();
        foreach (var n in problemas)
        {
            var explicacao = MensagensSefin.Explicar(n.CodigoRejeicao, n.MensagemRejeicao);
            pendencias.Add(new PendenciaNfse(
                n.Status == StatusNota.Rejeitada ? TipoPendencia.NotaRejeitada : TipoPendencia.NotaComErro,
                GravidadePendencia.Bloqueio,
                $"DPS {n.SerieDps}-{n.NumeroDps} rejeitada · {n.Tomador} · {n.ValorServico:C2}",
                explicacao.Mensagem, NotaId: n.Id, Dica: explicacao.Dica));
        }

        var idsNotas = notas.Select(n => n.Id);
        var eventos = await ctx.EventosNfse.AsNoTracking()
            .Where(e => idsNotas.Contains(e.NotaId)
                        && (e.Status == StatusEventoNfse.Rejeitado || e.Status == StatusEventoNfse.Erro)
                        && e.Nota!.Status == StatusNota.Autorizada)
            .OrderByDescending(e => e.Id).Take(20)
            .Select(e => new { e.NotaId, e.Nota!.NumeroNfse, e.MensagemErro, e.CodigoErro })
            .ToListAsync();
        foreach (var e in eventos.DistinctBy(e => e.NotaId))
        {
            var explicacao = MensagensSefin.Explicar(e.CodigoErro, e.MensagemErro);
            pendencias.Add(new PendenciaNfse(TipoPendencia.CancelamentoFalhou, GravidadePendencia.Atencao,
                $"Cancelamento da NFS-e {e.NumeroNfse} não foi registrado", explicacao.Mensagem,
                NotaId: e.NotaId, Dica: explicacao.Dica ?? "Tente cancelar de novo; se persistir, substitua a nota."));
        }
    }

    private static async Task PendenciasDeEmissoresAsync(AppDbContext ctx, int? emissorId, DateTime momento,
        List<PendenciaNfse> pendencias)
    {
        var q = ctx.EmissoresNfse.AsNoTracking().Where(e => e.Ativo);
        if (emissorId is not null) q = q.Where(e => e.Id == emissorId);
        var emissores = await q
            .Select(e => new
            {
                e.Id, e.RazaoSocial,
                ValidoAte = e.Certificado == null ? (DateTime?)null : e.Certificado.ValidoAte,
                TemServico = ctx.ServicosNfse.Any(s => s.EmissorId == e.Id && s.Ativo),
            })
            .ToListAsync();
        var ids = emissores.Select(e => e.Id).ToList();
        var proximo = momento.AddMonths(1);
        var aliquotas = await ctx.AliquotasMensais.AsNoTracking()
            .Where(a => ids.Contains(a.EmissorId)
                        && ((a.Ano == momento.Year && a.Mes == momento.Month) || (a.Ano == proximo.Year && a.Mes == proximo.Month)))
            .Select(a => new { a.EmissorId, a.Ano, a.Mes })
            .ToListAsync();

        foreach (var e in emissores)
        {
            if (e.ValidoAte is not { } validade)
                pendencias.Add(new PendenciaNfse(TipoPendencia.CertificadoAusente, GravidadePendencia.Bloqueio,
                    $"{e.RazaoSocial}: sem certificado digital", "Carregue o certificado A1 (.pfx) em Configuração.",
                    EmissorId: e.Id));
            else if (validade < momento)
                pendencias.Add(new PendenciaNfse(TipoPendencia.CertificadoVencido, GravidadePendencia.Bloqueio,
                    $"{e.RazaoSocial}: certificado vencido em {validade:dd/MM/yyyy}",
                    "Nenhuma nota sai até carregar um certificado novo.", EmissorId: e.Id));
            else if ((validade - momento).TotalDays <= NfseRegras.DiasAvisoVencimentoCertificado)
                pendencias.Add(new PendenciaNfse(TipoPendencia.CertificadoVencendo, GravidadePendencia.Aviso,
                    $"{e.RazaoSocial}: certificado vence em {validade:dd/MM/yyyy}",
                    $"Faltam {(int)Math.Ceiling((validade - momento).TotalDays)} dia(s). Renove com a certificadora.",
                    EmissorId: e.Id));

            if (!aliquotas.Any(a => a.EmissorId == e.Id && a.Ano == momento.Year && a.Mes == momento.Month))
                pendencias.Add(new PendenciaNfse(TipoPendencia.AliquotaAusente, GravidadePendencia.Bloqueio,
                    $"{e.RazaoSocial}: falta a alíquota de {momento:MM/yyyy}",
                    "Informe o ISS e os tributos do mês em Configuração.", EmissorId: e.Id));
            else if (momento.Day >= DiaAvisoAliquotaProximoMes
                     && !aliquotas.Any(a => a.EmissorId == e.Id && a.Ano == proximo.Year && a.Mes == proximo.Month))
                pendencias.Add(new PendenciaNfse(TipoPendencia.AliquotaProximoMesAusente, GravidadePendencia.Aviso,
                    $"{e.RazaoSocial}: falta a alíquota de {proximo:MM/yyyy}",
                    "Cadastre antes da virada do mês para não travar a emissão.", EmissorId: e.Id));

            if (!e.TemServico)
                pendencias.Add(new PendenciaNfse(TipoPendencia.SemServico, GravidadePendencia.Bloqueio,
                    $"{e.RazaoSocial}: nenhum serviço ativo", "Cadastre o serviço (código de tributação) em Configuração.",
                    EmissorId: e.Id));
        }
    }
}
