using System.Security.Cryptography;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Utils;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnalistaPalmaseg.Core.Services.Nfse;

public record FiltroPendencias(int? EmissorId = null, DateTime? AutorizadasAte = null, string? Tomador = null);

/// <summary>Nota autorizada cujo dinheiro ainda não foi confirmado na conta.</summary>
public record LinhaPendencia(int NotaId, string? NumeroNfse, string Emissor, string Tomador, string TomadorDocumento,
    DateTime Competencia, DateTime? AutorizadaEm, decimal ValorLiquido, int DiasEmAberto)
{
    public string Faixa => DiasEmAberto switch { <= 30 => "Até 30 dias", <= 60 => "31 a 60 dias", <= 90 => "61 a 90 dias", _ => "Mais de 90 dias" };
    public bool Atrasada => DiasEmAberto > 60;
}

public record ResumoPendencias(int Quantidade, decimal Total, IReadOnlyList<(string Faixa, int Quantidade, decimal Total)> PorFaixa);

public record ResultadoOfx(ImportacaoOfx Importacao, int Lidos, int Debitos, int Novos, int JaImportados, int Conciliados, int Pendentes);

/// <summary>Nota que pode corresponder a um crédito do extrato, com o motivo.</summary>
public record SugestaoConciliacao(NotaFiscalServico Nota, int Pontos, string Motivo)
{
    public string Texto => $"NFS-e {Nota.NumeroNfse} · {Nota.Tomador?.Nome} · {Auditoria.Moeda(Nota.ValorLiquido)} · {Motivo}";
    public string Titulo => $"NFS-e {Nota.NumeroNfse} · {Nota.Tomador?.Nome}";
    public string Detalhe => $"{Auditoria.Moeda(Nota.ValorLiquido)} · autorizada {Nota.DataAutorizacao:dd/MM/yyyy} · {Motivo}";
}

/// <summary>Conciliação financeira: marcar o recebimento das notas (à mão ou pelo extrato OFX) e listar o que falta receber.</summary>
public class RecebimentoNfseService(IDbContextFactory<AppDbContext> contextFactory)
{
    public const string OrigemManual = "Manual";
    public const string OrigemOfx = "OFX";
    public const string Automatica = "Automática";

    /// <summary>Até quantos dias depois da autorização um crédito ainda é candidato.</summary>
    public const int JanelaDias = 180;
    /// <summary>Pagamento registrado alguns dias antes da autorização (nota emitida depois do PIX) ainda vale.</summary>
    public const int ToleranciaAntesDias = 5;

    // ── Marcar à mão ─────────────────────────────────────────────────

    public async Task MarcarRecebidaAsync(int notaId, DateTime data, decimal valor, string? observacao, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var nota = await ctx.NotasFiscaisServico.FirstOrDefaultAsync(n => n.Id == notaId)
            ?? throw new InvalidOperationException("Nota não encontrada.");
        Marcar(ctx, nota, data, valor, observacao, usuario, OrigemManual, usuario);
        await ctx.SaveChangesAsync();
    }

    /// <param name="marcadoPor">Quem aparece na nota ("Automática" na conciliação automática).</param>
    /// <param name="usuario">Quem fez a ação (vai para a auditoria).</param>
    private static void Marcar(AppDbContext ctx, NotaFiscalServico nota, DateTime data, decimal valor, string? observacao,
        string? marcadoPor, string origem, string? usuario)
    {
        if (nota.Status != StatusNota.Autorizada)
            throw new InvalidOperationException("Só notas autorizadas podem ser marcadas como recebidas.");
        if (nota.RecebidoEm is not null)
            throw new InvalidOperationException($"A NFS-e {nota.NumeroNfse} já está marcada como recebida em {nota.RecebidoEm:dd/MM/yyyy}.");
        if (data.Date > DateTime.Today) throw new InvalidOperationException("A data do recebimento não pode ser futura.");
        if (valor <= 0) throw new InvalidOperationException("Informe o valor recebido.");

        nota.RecebidoEm = data.Date;
        nota.ValorRecebido = NfseRegras.Arredondar(valor);
        nota.RecebimentoOrigem = origem;
        nota.RecebimentoObservacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim()[..Math.Min(500, observacao.Trim().Length)];
        nota.RecebimentoPor = marcadoPor;
        nota.AtualizadoEm = DateTime.Now;
        var diferenca = nota.ValorRecebido.Value - nota.ValorLiquido;
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.RecebimentoMarcado, usuario,
            $"NFS-e {nota.NumeroNfse} recebida em {data:dd/MM/yyyy}: {Auditoria.Moeda(nota.ValorRecebido.Value)} " +
            (origem == OrigemOfx ? (marcadoPor == Automatica ? "(extrato, conciliação automática)" : "(extrato)") : "(marcada à mão)") +
            (diferenca == 0 ? "." : $", diferença de {Auditoria.Moeda(diferenca)} para o líquido da nota."),
            nota: nota);
    }

    /// <summary>Volta a nota para "a receber" e solta o lançamento do extrato, se houver.</summary>
    public async Task DesfazerAsync(int notaId, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var nota = await ctx.NotasFiscaisServico.FirstOrDefaultAsync(n => n.Id == notaId)
            ?? throw new InvalidOperationException("Nota não encontrada.");
        if (nota.RecebidoEm is null) return;
        var lancamentos = await ctx.LancamentosBancarios.Where(l => l.NotaId == notaId).ToListAsync();
        foreach (var l in lancamentos)
        {
            l.NotaId = null;
            l.Situacao = SituacaoLancamento.Pendente;
            l.ConciliadoPor = null;
            l.ConciliadoEm = null;
        }
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.RecebimentoDesfeito, usuario,
            $"Recebimento da NFS-e {nota.NumeroNfse} desfeito (era {nota.RecebidoEm:dd/MM/yyyy}, {Auditoria.Moeda(nota.ValorRecebido ?? 0)}).",
            nota: nota);
        nota.RecebidoEm = null;
        nota.ValorRecebido = null;
        nota.RecebimentoOrigem = null;
        nota.RecebimentoObservacao = null;
        nota.RecebimentoPor = null;
        nota.AtualizadoEm = DateTime.Now;
        await ctx.SaveChangesAsync();
    }

    // ── Pendências ───────────────────────────────────────────────────

    public async Task<List<LinhaPendencia>> PendenciasAsync(FiltroPendencias f, DateTime? hoje = null)
    {
        var dia = (hoje ?? DateTime.Today).Date;
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.NotasFiscaisServico.AsNoTracking().Where(n => n.Status == StatusNota.Autorizada && n.RecebidoEm == null);
        if (f.EmissorId is not null) q = q.Where(n => n.EmissorId == f.EmissorId);
        if (f.AutorizadasAte is { } ate) q = q.Where(n => n.DataAutorizacao < ate.Date.AddDays(1));
        if (!string.IsNullOrWhiteSpace(f.Tomador))
        {
            var texto = f.Tomador.Trim();
            var digitos = DocumentoFiscal.SomenteDigitos(texto);
            q = q.Where(n => EF.Functions.ILike(n.Tomador!.Nome, $"%{texto}%") || (digitos.Length >= 3 && n.Tomador!.Documento.Contains(digitos)));
        }
        var linhas = await q.OrderBy(n => n.DataAutorizacao).Select(n => new
        {
            n.Id, n.NumeroNfse, Emissor = n.Emissor!.RazaoSocial, Tomador = n.Tomador!.Nome, Doc = n.Tomador.Documento,
            n.Competencia, n.DataAutorizacao, n.ValorLiquido,
        }).ToListAsync();
        return linhas.Select(n => new LinhaPendencia(n.Id, n.NumeroNfse, n.Emissor, n.Tomador, DocumentoFiscal.Formatar(n.Doc),
            n.Competencia, n.DataAutorizacao, n.ValorLiquido,
            Math.Max(0, (dia - (n.DataAutorizacao ?? n.Competencia).Date).Days))).ToList();
    }

    public static ResumoPendencias Resumir(IReadOnlyList<LinhaPendencia> linhas) => new(
        linhas.Count, linhas.Sum(l => l.ValorLiquido),
        new[] { "Até 30 dias", "31 a 60 dias", "61 a 90 dias", "Mais de 90 dias" }
            .Select(f => (f, linhas.Count(l => l.Faixa == f), linhas.Where(l => l.Faixa == f).Sum(l => l.ValorLiquido))).ToList());

    // ── Extrato bancário (OFX) ───────────────────────────────────────

    public async Task<ResultadoOfx> ImportarOfxAsync(int emissorId, string nomeArquivo, byte[] dados, string? usuario)
    {
        var hash = Convert.ToHexString(SHA256.HashData(dados)).ToLowerInvariant();
        var extrato = LeitorOfx.Ler(dados);

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var emissor = await ctx.EmissoresNfse.FirstOrDefaultAsync(e => e.Id == emissorId)
            ?? throw new InvalidOperationException("Emissor não encontrado.");
        var anterior = await ctx.ImportacoesOfx.AsNoTracking().FirstOrDefaultAsync(i => i.EmissorId == emissorId && i.HashArquivo == hash);
        if (anterior is not null)
            throw new InvalidOperationException($"Este arquivo já foi importado em {anterior.ImportadoEm:dd/MM/yyyy HH:mm}{(anterior.ImportadoPor is null ? "" : " por " + anterior.ImportadoPor)}.");

        var conta = extrato.Conta;
        var creditos = extrato.Transacoes.Where(t => t.Valor > 0).ToList();
        var fitIds = creditos.Select(t => t.FitId).ToList();
        var existentes = (await ctx.LancamentosBancarios.Where(l => l.EmissorId == emissorId && l.Conta == conta && fitIds.Contains(l.FitId))
            .Select(l => l.FitId).ToListAsync()).ToHashSet();

        var imp = new ImportacaoOfx
        {
            EmissorId = emissorId, NomeArquivo = Path.GetFileName(nomeArquivo), HashArquivo = hash,
            Banco = extrato.Banco, Conta = conta, PeriodoDe = extrato.De, PeriodoAte = extrato.Ate,
            QtdeLancamentos = extrato.Transacoes.Count, ImportadoEm = DateTime.Now, ImportadoPor = usuario,
        };
        ctx.ImportacoesOfx.Add(imp);
        var novos = creditos.Where(t => !existentes.Contains(t.FitId)).DistinctBy(t => t.FitId).ToList();
        foreach (var t in novos)
            ctx.LancamentosBancarios.Add(new LancamentoBancario
            {
                Importacao = imp, EmissorId = emissorId, Conta = conta, FitId = t.FitId[..Math.Min(100, t.FitId.Length)], Data = t.Data,
                Valor = t.Valor, Descricao = t.Descricao[..Math.Min(500, t.Descricao.Length)], Documento = t.Documento,
            });
        imp.QtdeNovos = novos.Count;
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.ExtratoBancarioImportado, usuario,
            $"Extrato {imp.NomeArquivo} (banco {extrato.Banco}, conta {conta}, {extrato.De:dd/MM/yyyy} a {extrato.Ate:dd/MM/yyyy}): " +
            $"{creditos.Count} crédito(s), {novos.Count} novo(s).", emissor: emissor);
        try { await ctx.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException("Este extrato está sendo importado por outra estação agora. Tente de novo em instantes.");
        }

        var conciliados = await ConciliarAutomaticoAsync(emissorId, usuario);
        await ctx.ImportacoesOfx.Where(i => i.Id == imp.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.QtdeConciliados, conciliados));
        imp.QtdeConciliados = conciliados;
        var pendentes = await ctx.LancamentosBancarios.CountAsync(l => l.ImportacaoId == imp.Id && l.Situacao == SituacaoLancamento.Pendente);
        return new ResultadoOfx(imp, extrato.Transacoes.Count, extrato.Transacoes.Count - creditos.Count, novos.Count,
            creditos.Count - novos.Count, conciliados, pendentes);
    }

    /// <summary>
    /// Casa créditos pendentes com notas a receber do mesmo CNPJ: mesmo valor líquido, dentro da janela de datas.
    /// Só concilia sozinho quando há uma única candidata, ou quando uma só delas tem o CPF/CNPJ ou o nome do
    /// tomador na descrição do lançamento. O resto fica para o usuário escolher entre as sugestões.
    /// </summary>
    public async Task<int> ConciliarAutomaticoAsync(int emissorId, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var lancamentos = await ctx.LancamentosBancarios
            .Where(l => l.EmissorId == emissorId && l.Situacao == SituacaoLancamento.Pendente).OrderBy(l => l.Data).ThenBy(l => l.Id).ToListAsync();
        if (lancamentos.Count == 0) return 0;
        var valores = lancamentos.Select(l => l.Valor).Distinct().ToList();
        var notas = await ctx.NotasFiscaisServico.Include(n => n.Tomador)
            .Where(n => n.EmissorId == emissorId && n.Status == StatusNota.Autorizada && n.RecebidoEm == null && valores.Contains(n.ValorLiquido))
            .ToListAsync();

        var usadas = new HashSet<int>();
        var total = 0;
        foreach (var l in lancamentos)
        {
            var candidatas = notas.Where(n => !usadas.Contains(n.Id) && n.ValorLiquido == l.Valor && NaJanela(n, l.Data))
                .Select(n => (Nota: n, Pontos: Pontuar(n, l.Descricao).Pontos)).ToList();
            NotaFiscalServico? escolhida = null;
            if (candidatas.Count == 1) escolhida = candidatas[0].Nota;
            else if (candidatas.Count > 1)
            {
                var max = candidatas.Max(c => c.Pontos);
                var melhores = candidatas.Where(c => c.Pontos == max).ToList();
                if (max > 0 && melhores.Count == 1) escolhida = melhores[0].Nota;
            }
            if (escolhida is null) continue;

            Marcar(ctx, escolhida, l.Data, l.Valor, $"Extrato: {l.Descricao}", Automatica, OrigemOfx, usuario);
            l.NotaId = escolhida.Id;
            l.Situacao = SituacaoLancamento.Conciliado;
            l.ConciliadoPor = Automatica;
            l.ConciliadoEm = DateTime.Now;
            usadas.Add(escolhida.Id);
            total++;
        }
        await ctx.SaveChangesAsync();
        return total;
    }

    /// <summary>
    /// Notas que podem ser o crédito: valor igual primeiro, depois próximo (até 5%) ou do tomador citado na
    /// descrição (pagamento a mais/menos, juros, tarifa descontada), as mais prováveis primeiro.
    /// </summary>
    public async Task<List<SugestaoConciliacao>> SugestoesAsync(long lancamentoId)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var l = await ctx.LancamentosBancarios.AsNoTracking().FirstAsync(x => x.Id == lancamentoId);
        var min = l.Valor * 0.95m;
        var max = l.Valor * 1.05m;
        var notas = await ctx.NotasFiscaisServico.AsNoTracking().Include(n => n.Tomador)
            .Where(n => n.EmissorId == l.EmissorId && n.Status == StatusNota.Autorizada && n.RecebidoEm == null)
            .Select(NotaFiscalService.ProjecaoLista).ToListAsync();
        return notas.Where(n => NaJanela(n, l.Data)).Select(n =>
            {
                var (pontos, motivo) = Pontuar(n, l.Descricao);
                if (pontos == 0 && (n.ValorLiquido < min || n.ValorLiquido > max)) return null;
                if (n.ValorLiquido == l.Valor) { pontos += 10; motivo = "mesmo valor" + (motivo.Length > 0 ? ", " + motivo : ""); }
                else motivo = $"diferença de {Auditoria.Moeda(l.Valor - n.ValorLiquido)}" + (motivo.Length > 0 ? ", " + motivo : "");
                return new SugestaoConciliacao(n, pontos, motivo);
            })
            .OfType<SugestaoConciliacao>()
            .OrderByDescending(s => s.Pontos).ThenBy(s => Math.Abs(l.Valor - s.Nota.ValorLiquido))
            .ThenBy(s => Math.Abs((l.Data - (s.Nota.DataAutorizacao ?? s.Nota.Competencia)).TotalDays))
            .Take(20).ToList();
    }

    public async Task VincularAsync(long lancamentoId, int notaId, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var l = await ctx.LancamentosBancarios.FirstOrDefaultAsync(x => x.Id == lancamentoId)
            ?? throw new InvalidOperationException("Lançamento não encontrado.");
        if (l.Situacao == SituacaoLancamento.Conciliado) throw new InvalidOperationException("Este lançamento já está conciliado.");
        var nota = await ctx.NotasFiscaisServico.FirstOrDefaultAsync(n => n.Id == notaId)
            ?? throw new InvalidOperationException("Nota não encontrada.");
        if (nota.EmissorId != l.EmissorId) throw new InvalidOperationException("A nota é de outro CNPJ.");
        Marcar(ctx, nota, l.Data, l.Valor, $"Extrato: {l.Descricao}", usuario, OrigemOfx, usuario);
        l.NotaId = nota.Id;
        l.Situacao = SituacaoLancamento.Conciliado;
        l.ConciliadoPor = usuario;
        l.ConciliadoEm = DateTime.Now;
        await ctx.SaveChangesAsync();
    }

    /// <summary>Crédito que não é de nota (transferência entre contas, estorno...): sai da lista de pendentes.</summary>
    public async Task IgnorarAsync(long lancamentoId, bool ignorar, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var l = await ctx.LancamentosBancarios.FirstOrDefaultAsync(x => x.Id == lancamentoId)
            ?? throw new InvalidOperationException("Lançamento não encontrado.");
        if (l.Situacao == SituacaoLancamento.Conciliado)
            throw new InvalidOperationException("Lançamento conciliado: desfaça o recebimento da nota antes.");
        l.Situacao = ignorar ? SituacaoLancamento.Ignorado : SituacaoLancamento.Pendente;
        l.ConciliadoPor = ignorar ? usuario : null;
        l.ConciliadoEm = ignorar ? DateTime.Now : null;
        await ctx.SaveChangesAsync();
    }

    public async Task<List<LancamentoBancario>> GetLancamentosAsync(int emissorId, SituacaoLancamento? situacao, DateTime? de, DateTime? ate)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.LancamentosBancarios.AsNoTracking().Include(l => l.Nota).ThenInclude(n => n!.Tomador)
            .Where(l => l.EmissorId == emissorId);
        if (situacao is not null) q = q.Where(l => l.Situacao == situacao);
        if (de is { } d) q = q.Where(l => l.Data >= d.Date);
        if (ate is { } a) q = q.Where(l => l.Data < a.Date.AddDays(1));
        var lista = await q.OrderByDescending(l => l.Data).ThenByDescending(l => l.Id).Take(3000).ToListAsync();
        foreach (var l in lista) if (l.Nota is not null) { l.Nota.XmlDps = null; l.Nota.XmlNfse = null; l.Nota.DanfsePdf = null; }
        return lista;
    }

    public async Task<List<ImportacaoOfx>> GetImportacoesAsync(int emissorId)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.ImportacoesOfx.AsNoTracking().Where(i => i.EmissorId == emissorId)
            .OrderByDescending(i => i.Id).Take(100).ToListAsync();
    }

    // ── Regras de casamento ──────────────────────────────────────────

    private static bool NaJanela(NotaFiscalServico n, DateTime data)
    {
        var base_ = (n.DataAutorizacao ?? n.Competencia).Date;
        return data.Date >= base_.AddDays(-ToleranciaAntesDias) && data.Date <= base_.AddDays(JanelaDias);
    }

    private static readonly HashSet<string> Comuns = new(StringComparer.OrdinalIgnoreCase)
    {
        "LTDA", "S.A.", "SA", "CIA", "COMPANHIA", "SEGUROS", "SEGURADORA", "GERAIS", "BRASIL", "DE", "DA", "DO", "DOS", "DAS",
        "PIX", "TED", "DOC", "TRANSF", "TRANSFERENCIA", "RECEBIDO", "RECEBIDA", "CREDITO", "PAGAMENTO", "ME", "EPP",
    };

    /// <summary>CPF/CNPJ do tomador na descrição vale 2; um pedaço do nome (palavra de 4+ letras, sem as comuns) vale 1.</summary>
    internal static (int Pontos, string Motivo) Pontuar(NotaFiscalServico n, string descricao)
    {
        if (n.Tomador is null || string.IsNullOrWhiteSpace(descricao)) return (0, "");
        var desc = Normalizar(descricao);
        var digitosDesc = DocumentoFiscal.SomenteDigitos(descricao);
        var doc = n.Tomador.Documento;
        if (doc.Length >= 11 && (digitosDesc.Contains(doc) || (doc.Length == 14 && digitosDesc.Contains(doc[..8]))))
            return (2, "CPF/CNPJ do tomador na descrição");
        var palavras = Normalizar(n.Tomador.Nome).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Length >= 4 && !Comuns.Contains(p)).ToList();
        var achou = palavras.FirstOrDefault(p => desc.Split(' ').Contains(p));
        return achou is null ? (0, "") : (1, $"\"{achou}\" na descrição");
    }

    private static string Normalizar(string s)
    {
        var d = s.ToUpperInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder();
        foreach (var c in d)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return sb.ToString();
    }
}
