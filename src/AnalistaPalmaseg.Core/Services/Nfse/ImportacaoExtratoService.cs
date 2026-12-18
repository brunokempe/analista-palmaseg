using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Utils;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Correção feita na revisão de uma linha.</summary>
public record EdicaoItemExtrato(int ItemId, bool Selecionado, string Segurado, string? Documento, decimal ValorComissao);

/// <summary>Resumo para o histórico (sem PDF nem linhas).</summary>
public record ResumoImportacaoExtrato(
    int Id, string NomeArquivo, string? Seguradora, string? NumeroExtrato, DateTime Competencia,
    decimal TotalLido, decimal? TotalImpresso, int QtdeItens, int QtdeNotas,
    StatusImportacaoExtrato Status, DateTime CriadoEm, string? CriadoPor)
{
    public bool? TotalConfere => TotalImpresso is { } t ? Math.Abs(t - TotalLido) <= 0.01m : null;

    public string StatusTexto => Status switch
    {
        StatusImportacaoExtrato.EmRevisao => QtdeNotas > 0 ? "Emitida em parte" : "Em revisão",
        StatusImportacaoExtrato.Emitida => "Emitida",
        _ => "Descartada",
    };
}

/// <summary>Resultado da emissão em lote: o que foi para a fila e o que ficou de fora.</summary>
public record ResultadoEmissaoLote(int NotasEnfileiradas, IReadOnlyList<string> Problemas);

/// <summary>
/// Importação de extrato de comissão: lê o PDF (leitor local), confere totais, bloqueia duplicados,
/// liga cada linha a apólice/seguro do gestor e emite as notas em lote.
/// </summary>
public class ImportacaoExtratoService(
    IDbContextFactory<AppDbContext> contextFactory,
    IExtratorExtrato extrator,
    CadastroNfseService cadastro,
    NotaFiscalService notas)
{
    public const string PrefixoReferencia = "EXTRATO:";

    // ── Importar ──────────────────────────────────────────────────────

    public async Task<ImportacaoExtrato> ImportarAsync(int emissorId, byte[] pdf, string nomeArquivo, DateTime competencia,
        string? usuario, CancellationToken ct = default)
    {
        var hash = Convert.ToHexString(SHA256.HashData(pdf)).ToLowerInvariant();
        await using (var ctx = await contextFactory.CreateDbContextAsync(ct))
        {
            var anterior = await ctx.ImportacoesExtrato.AsNoTracking()
                .Where(i => i.EmissorId == emissorId && i.HashArquivo == hash)
                .Select(i => new { i.Id, i.CriadoEm, i.CriadoPor })
                .FirstOrDefaultAsync(ct);
            if (anterior is not null)
                throw new InvalidOperationException(
                    $"Este arquivo já foi importado em {anterior.CriadoEm:dd/MM/yyyy HH:mm}" +
                    (anterior.CriadoPor is null ? "" : $" por {anterior.CriadoPor}") + $" (importação #{anterior.Id}).");
        }

        var lido = await extrator.LerAsync(pdf, ct);
        if (lido.Linhas.Count == 0)
            throw new InvalidOperationException("Nenhuma linha de comissão foi encontrada no PDF." +
                (lido.Avisos.Count > 0 ? " " + string.Join(" ", lido.Avisos) : ""));

        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var avisos = new List<string>(lido.Avisos);
        var seguradoraId = await AcharSeguradoraAsync(db, lido.CnpjSeguradora, lido.Seguradora, ct);
        if (seguradoraId is null)
            avisos.Add($"Seguradora \"{lido.Seguradora}\" não encontrada no cadastro: escolha na revisão.");

        if (seguradoraId is not null && !string.IsNullOrWhiteSpace(lido.NumeroExtrato))
        {
            var mesmoNumero = await db.ImportacoesExtrato.AsNoTracking()
                .Where(i => i.SeguradoraId == seguradoraId && i.NumeroExtrato == lido.NumeroExtrato
                            && i.Status != StatusImportacaoExtrato.Descartada)
                .Select(i => new { i.Id, i.CriadoEm })
                .FirstOrDefaultAsync(ct);
            if (mesmoNumero is not null)
                avisos.Add($"O extrato nº {lido.NumeroExtrato} desta seguradora já foi importado em {mesmoNumero.CriadoEm:dd/MM/yyyy} " +
                           $"(importação #{mesmoNumero.Id}). Confira antes de emitir.");
        }

        var importacao = new ImportacaoExtrato
        {
            EmissorId = emissorId,
            SeguradoraId = seguradoraId,
            SeguradoraLida = lido.Seguradora,
            CnpjSeguradoraLido = lido.CnpjSeguradora,
            NumeroExtrato = lido.NumeroExtrato,
            DataExtrato = lido.DataExtrato,
            PeriodoDe = lido.PeriodoDe,
            PeriodoAte = lido.PeriodoAte,
            NomeArquivo = Path.GetFileName(nomeArquivo),
            HashArquivo = hash,
            ArquivoPdf = pdf,
            TotalImpresso = lido.TotalComissaoImpresso,
            Competencia = new DateTime(competencia.Year, competencia.Month, 1),
            Modo = ModoEmissaoExtrato.AgrupadaNaSeguradora,
            ModeloIa = lido.Modelo,
            TokensEntrada = lido.TokensEntrada,
            TokensSaida = lido.TokensSaida,
            CriadoPor = usuario,
            Itens = lido.Linhas.Select((l, i) => new ItemExtrato
            {
                Ordem = i + 1,
                Segurado = l.Segurado,
                DocumentoSegurado = l.Documento,
                NumeroApolice = l.Apolice,
                Endosso = l.Endosso,
                Proposta = l.Proposta,
                Parcela = l.Parcela,
                Ramo = l.Ramo,
                Premio = l.Premio,
                PercentualComissao = l.PercentualComissao,
                ValorComissao = l.ValorComissao,
                // Estornos ficam fora por padrão; quem revisa decide.
                Selecionado = l.ValorComissao > 0,
            }).ToList(),
        };
        importacao.TotalLido = importacao.Itens.Sum(i => i.ValorComissao);
        if (importacao.Itens.Any(i => i.ValorComissao < 0))
            avisos.Add("Há estornos (valores negativos); eles começam desmarcados.");

        await VincularAsync(db, importacao, ct);
        importacao.AvisosLeitura = avisos.Count == 0 ? null : string.Join(Environment.NewLine, avisos);

        db.ImportacoesExtrato.Add(importacao);
        Auditoria.Registrar(db, AcaoAuditoriaNfse.ExtratoImportado, usuario,
            $"Extrato {importacao.NomeArquivo} ({importacao.SeguradoraLida ?? "seguradora não identificada"}" +
            (importacao.NumeroExtrato is null ? "" : $", nº {importacao.NumeroExtrato}") +
            $"): {importacao.Itens.Count} linha(s), {Auditoria.Moeda(importacao.TotalLido)}" +
            (importacao.TotalConfere == false ? $", total impresso {Auditoria.Moeda(importacao.TotalImpresso!.Value)} não confere" : "") + ".",
            emissorId: emissorId);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException("Este arquivo acabou de ser importado por outra estação.");
        }
        return importacao;
    }

    private static async Task<int?> AcharSeguradoraAsync(AppDbContext db, string? cnpj, string? nome, CancellationToken ct)
    {
        var seguradoras = await db.Seguradoras.AsNoTracking().Select(s => new { s.Id, s.Nome, s.Cnpj, s.Ativo }).ToListAsync(ct);
        if (cnpj is { Length: 14 })
        {
            var porCnpj = seguradoras.FirstOrDefault(s => DocumentoFiscal.SomenteDigitos(s.Cnpj) == cnpj);
            if (porCnpj is not null) return porCnpj.Id;
        }
        if (string.IsNullOrWhiteSpace(nome)) return null;
        // Por nome: o cadastro costuma ter o nome curto ("Porto") e o extrato o nome completo.
        var lido = NomeNormalizado(nome);
        var candidatas = seguradoras
            .Where(s => NomeNormalizado(s.Nome) is { Length: >= 3 } n && (lido.Contains(n) || n.Contains(lido)))
            .OrderByDescending(s => s.Ativo).ThenByDescending(s => s.Nome.Length)
            .ToList();
        return candidatas.Count > 0 ? candidatas[0].Id : null;
    }

    /// <summary>Liga cada linha à apólice do gestor (pelo número) ou ao seguro novo (pelo nome do segurado).</summary>
    private static async Task VincularAsync(AppDbContext db, ImportacaoExtrato imp, CancellationToken ct)
    {
        var numeros = imp.Itens.Select(i => DocumentoFiscal.SomenteDigitos(i.NumeroApolice)).Where(n => n.Length >= 4).ToHashSet();
        var apolices = numeros.Count == 0
            ? []
            : (await db.Apolices.AsNoTracking().Select(a => new { a.Id, a.NumeroApolice, a.Segurado }).ToListAsync(ct))
                .Where(a => numeros.Contains(DocumentoFiscal.SomenteDigitos(a.NumeroApolice)))
                .ToList();

        var nomes = imp.Itens.Select(i => NomeNormalizado(i.Segurado)).Where(n => n.Length > 0).ToHashSet();
        var segurosNovos = (await db.SeguroNovos.AsNoTracking().Select(s => new { s.Id, s.Segurado, s.Cia }).ToListAsync(ct))
            .Where(s => nomes.Contains(NomeNormalizado(s.Segurado)))
            .ToList();
        var cia = NomeNormalizado(imp.SeguradoraLida ?? "");

        foreach (var item in imp.Itens)
        {
            item.ApoliceId = null;
            item.SeguroNovoId = null;
            item.Vinculo = null;
            var numero = DocumentoFiscal.SomenteDigitos(item.NumeroApolice);
            var apolice = numero.Length >= 4 ? apolices.FirstOrDefault(a => DocumentoFiscal.SomenteDigitos(a.NumeroApolice) == numero) : null;
            if (apolice is not null)
            {
                item.ApoliceId = apolice.Id;
                item.Vinculo = $"Apólice {apolice.NumeroApolice} · {apolice.Segurado}";
                continue;
            }
            var nome = NomeNormalizado(item.Segurado);
            var novos = segurosNovos.Where(s => NomeNormalizado(s.Segurado) == nome).ToList();
            var novo = novos.FirstOrDefault(s => cia.Length > 0 && NomeNormalizado(s.Cia) is { Length: >= 3 } c && (cia.Contains(c) || c.Contains(cia)))
                       ?? (novos.Count == 1 ? novos[0] : null);
            if (novo is not null)
            {
                item.SeguroNovoId = novo.Id;
                item.Vinculo = $"Seguro novo #{novo.Id} · {novo.Segurado} ({novo.Cia})";
            }
        }
    }

    /// <summary>Maiúsculas, sem acento, sem pontuação e sem "S.A.", "SEGUROS", "CIA" etc.</summary>
    public static string NomeNormalizado(string? nome)
    {
        if (string.IsNullOrWhiteSpace(nome)) return "";
        var sb = new StringBuilder();
        foreach (var c in nome.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : ' ');
        }
        var ignorar = new HashSet<string> { "SA", "S", "A", "CIA", "COMPANHIA", "DE", "DA", "DO", "SEGUROS", "SEGURO", "SEGURADORA", "GERAIS", "PREVIDENCIA", "LTDA", "E" };
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => !ignorar.Contains(p)));
    }

    // ── Consulta e revisão ────────────────────────────────────────────

    public async Task<List<ResumoImportacaoExtrato>> GetHistoricoAsync(int? emissorId = null, int limite = 200)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.ImportacoesExtrato.AsNoTracking();
        if (emissorId is not null) q = q.Where(i => i.EmissorId == emissorId);
        return await q.OrderByDescending(i => i.Id).Take(limite)
            .Select(i => new ResumoImportacaoExtrato(
                i.Id, i.NomeArquivo, i.Seguradora != null ? i.Seguradora.Nome : i.SeguradoraLida, i.NumeroExtrato, i.Competencia,
                i.TotalLido, i.TotalImpresso, i.Itens.Count, i.Itens.Where(x => x.NotaId != null).Select(x => x.NotaId).Distinct().Count(),
                i.Status, i.CriadoEm, i.CriadoPor))
            .ToListAsync();
    }

    public async Task<ImportacaoExtrato?> GetAsync(int id)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var imp = await ctx.ImportacoesExtrato.AsNoTracking()
            .Include(i => i.Seguradora)
            .Include(i => i.Itens.OrderBy(x => x.Ordem)).ThenInclude(x => x.Nota)
            .AsSplitQuery()
            .FirstOrDefaultAsync(i => i.Id == id);
        if (imp is not null)
        {
            imp.ArquivoPdf = null; // pesado; quem precisar usa ObterPdfAsync
            foreach (var item in imp.Itens.Where(x => x.Nota is not null))
            {
                item.Nota!.XmlDps = null;
                item.Nota.XmlNfse = null;
                item.Nota.DanfsePdf = null;
            }
        }
        return imp;
    }

    public async Task<List<Seguradora>> GetSeguradorasAsync()
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.Seguradoras.AsNoTracking().OrderByDescending(s => s.Ativo).ThenBy(s => s.Nome).ToListAsync();
    }

    public async Task<byte[]?> ObterPdfAsync(int id)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.ImportacoesExtrato.Where(i => i.Id == id).Select(i => i.ArquivoPdf).FirstOrDefaultAsync();
    }

    public async Task SalvarRevisaoAsync(int id, int? seguradoraId, DateTime competencia, ModoEmissaoExtrato modo,
        string? rodape, IReadOnlyCollection<EdicaoItemExtrato> itens)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var imp = await ctx.ImportacoesExtrato.Include(i => i.Itens).FirstOrDefaultAsync(i => i.Id == id)
                  ?? throw new InvalidOperationException("Importação não encontrada.");
        if (imp.Status != StatusImportacaoExtrato.EmRevisao)
            throw new InvalidOperationException("Esta importação já foi emitida ou descartada.");

        imp.SeguradoraId = seguradoraId;
        imp.Competencia = new DateTime(competencia.Year, competencia.Month, 1);
        imp.Modo = modo;
        imp.Rodape = string.IsNullOrWhiteSpace(rodape) ? null : rodape.Trim();
        foreach (var ed in itens)
        {
            var item = imp.Itens.FirstOrDefault(i => i.Id == ed.ItemId);
            if (item is null || item.NotaId is not null) continue; // linha já emitida não muda
            item.Selecionado = ed.Selecionado;
            item.Segurado = ed.Segurado.Trim();
            var doc = DocumentoFiscal.SomenteDigitos(ed.Documento);
            item.DocumentoSegurado = doc.Length == 0 ? null : doc;
            item.ValorComissao = decimal.Round(ed.ValorComissao, 2);
        }
        imp.TotalLido = imp.Itens.Sum(i => i.ValorComissao);
        await ctx.SaveChangesAsync();
    }

    public async Task DescartarAsync(int id, string? usuario = null)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var imp = await ctx.ImportacoesExtrato.Include(i => i.Itens).FirstOrDefaultAsync(i => i.Id == id)
                  ?? throw new InvalidOperationException("Importação não encontrada.");
        if (imp.Itens.Any(i => i.NotaId is not null))
            throw new InvalidOperationException("Já há notas emitidas desta importação; cancele-as na tela de notas.");
        imp.Status = StatusImportacaoExtrato.Descartada;
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.ExtratoDescartado, usuario,
            $"Importação #{imp.Id} ({imp.NomeArquivo}) descartada.", emissorId: imp.EmissorId);
        await ctx.SaveChangesAsync();
    }

    // ── Emissão em lote ───────────────────────────────────────────────

    /// <summary>
    /// Enfileira as notas da importação. Pode ser chamado de novo depois de uma falha: só emite
    /// as linhas selecionadas que ainda não têm nota. Duas estações ao mesmo tempo: a segunda recebe aviso.
    /// </summary>
    public async Task<ResultadoEmissaoLote> EmitirAsync(int id, int servicoId, string? usuario)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        await using var tx = await ctx.Database.BeginTransactionAsync();
        try
        {
            await ctx.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"ImportacoesExtrato\" WHERE \"Id\" = {id} FOR UPDATE NOWAIT");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new InvalidOperationException("Outra estação está emitindo esta importação agora.");
        }

        var imp = await ctx.ImportacoesExtrato.Include(i => i.Seguradora).Include(i => i.Itens)
                      .FirstOrDefaultAsync(i => i.Id == id)
                  ?? throw new InvalidOperationException("Importação não encontrada.");
        if (imp.Status == StatusImportacaoExtrato.Descartada)
            throw new InvalidOperationException("Esta importação foi descartada.");

        var servico = await ctx.ServicosNfse.AsNoTracking().FirstOrDefaultAsync(s => s.Id == servicoId && s.EmissorId == imp.EmissorId)
                      ?? throw new InvalidOperationException("Escolha um serviço do emissor desta importação.");
        // Notas já criadas para esta importação (ex.: a estação caiu antes de gravar o vínculo): religa em vez de duplicar.
        var prefixo = $"{PrefixoReferencia}{imp.Id}";
        var existentes = (await ctx.NotasFiscaisServico.AsNoTracking()
                .Where(n => n.ReferenciaExterna != null && n.ReferenciaExterna.StartsWith(prefixo)
                            && n.Status != StatusNota.Cancelada && n.Status != StatusNota.Substituida)
                .Select(n => new { n.Id, n.ReferenciaExterna }).ToListAsync())
            .GroupBy(n => n.ReferenciaExterna!).ToDictionary(g => g.Key, g => g.Max(n => n.Id));
        foreach (var item in imp.Itens.Where(i => i.Selecionado && i.NotaId is null))
        {
            if (imp.Modo == ModoEmissaoExtrato.AgrupadaNaSeguradora && existentes.TryGetValue(prefixo, out var agrupada))
                item.NotaId = agrupada;
            else if (existentes.TryGetValue($"{prefixo}:{item.Id}", out var propria))
                item.NotaId = propria;
        }

        var pendentes = imp.Itens.Where(i => i.Selecionado && i.NotaId is null).OrderBy(i => i.Ordem).ToList();
        if (!imp.Itens.Any(i => i.Selecionado))
            throw new InvalidOperationException("Nenhuma linha selecionada.");

        var problemas = new List<string>();
        if (pendentes.Count == 0)
            problemas.Add("Todas as linhas selecionadas já têm nota.");

        var enfileiradas = 0;
        var cabecalho = DescreverExtrato(imp);

        if (pendentes.Count == 0)
        {
            // nada a enfileirar; só fecha a importação abaixo
        }
        else if (imp.Modo == ModoEmissaoExtrato.AgrupadaNaSeguradora)
        {
            var seguradora = imp.Seguradora ?? throw new InvalidOperationException("Escolha a seguradora da importação.");
            var cnpj = DocumentoFiscal.SomenteDigitos(seguradora.Cnpj);
            if (!DocumentoFiscal.CnpjValido(cnpj))
                throw new InvalidOperationException($"Cadastre o CNPJ da seguradora {seguradora.Nome} (Definições › Metas) para emitir a nota.");
            var total = pendentes.Sum(i => i.ValorComissao);
            if (total <= 0)
                throw new InvalidOperationException("A soma das linhas selecionadas precisa ser maior que zero.");

            var tomador = await cadastro.GarantirTomadorAsync(new Tomador
            {
                Documento = cnpj, Nome = seguradora.Nome, SeguradoraId = seguradora.Id, Origem = OrigemTomador.Automatica,
            });
            var descricao = Juntar(servico.DescricaoPadrao, $"{cabecalho} · {pendentes.Count} lançamento(s).", imp.Rodape);
            var nota = await notas.EmitirAsync(new PedidoEmissao(imp.EmissorId, servico.Id, tomador.Id, imp.Competencia,
                total, 0m, servico.IssRetidoPadrao, descricao, $"{PrefixoReferencia}{imp.Id}"), usuario);
            foreach (var item in pendentes) item.NotaId = nota.Id;
            enfileiradas = 1;
        }
        else
        {
            foreach (var item in pendentes)
            {
                if (item.ValorComissao <= 0)
                {
                    problemas.Add($"Linha {item.Ordem} ({item.Segurado}): valor {item.ValorComissao:C2} não gera nota; desmarque.");
                    continue;
                }
                var doc = DocumentoFiscal.SomenteDigitos(item.DocumentoSegurado);
                if (!(DocumentoFiscal.CpfValido(doc) || DocumentoFiscal.CnpjValido(doc)))
                {
                    var cliente = await DocumentoDoClientePorNomeAsync(ctx, item.Segurado);
                    if (cliente is null)
                    {
                        problemas.Add($"Linha {item.Ordem} ({item.Segurado}): informe o CPF/CNPJ do segurado.");
                        continue;
                    }
                    doc = cliente;
                }
                try
                {
                    var tomador = await cadastro.GarantirTomadorAsync(new Tomador { Documento = doc, Nome = item.Segurado });
                    var detalhe = string.Join(" · ", new[]
                    {
                        item.NumeroApolice is null ? null : $"Apólice {item.NumeroApolice}",
                        item.Endosso is null ? null : $"endosso {item.Endosso}",
                        item.Parcela is null ? null : $"parcela {item.Parcela}",
                    }.Where(x => x is not null));
                    var descricao = Juntar(servico.DescricaoPadrao, detalhe, cabecalho, imp.Rodape);
                    var nota = await notas.EmitirAsync(new PedidoEmissao(imp.EmissorId, servico.Id, tomador.Id, imp.Competencia,
                        item.ValorComissao, 0m, servico.IssRetidoPadrao, descricao, $"{PrefixoReferencia}{imp.Id}:{item.Id}"), usuario);
                    item.NotaId = nota.Id;
                    enfileiradas++;
                    await ctx.SaveChangesAsync(); // grava a cada nota: uma falha adiante não duplica as anteriores
                }
                catch (InvalidOperationException ex)
                {
                    problemas.Add($"Linha {item.Ordem} ({item.Segurado}): {ex.Message}");
                }
            }
        }

        if (imp.Itens.Where(i => i.Selecionado).All(i => i.NotaId is not null))
        {
            imp.Status = StatusImportacaoExtrato.Emitida;
            imp.EmitidaEm = DateTime.Now;
            imp.EmitidaPor = usuario;
        }
        if (enfileiradas > 0 || problemas.Count > 0)
            Auditoria.Registrar(ctx, AcaoAuditoriaNfse.ExtratoEmitido, usuario,
                $"Importação #{imp.Id} ({imp.NomeArquivo}): {enfileiradas} nota(s) enviada(s)" +
                (imp.Modo == ModoEmissaoExtrato.AgrupadaNaSeguradora ? " agrupada(s) na seguradora" : " por segurado") +
                (problemas.Count > 0 ? $", {problemas.Count} linha(s) de fora" : "") + ".",
                emissorId: imp.EmissorId);
        await ctx.SaveChangesAsync();
        await tx.CommitAsync();
        return new ResultadoEmissaoLote(enfileiradas, problemas);
    }

    /// <summary>CPF/CNPJ do cliente com exatamente esse nome no cadastro (ignora acento e caixa); null se 0 ou mais de 1.</summary>
    private static async Task<string?> DocumentoDoClientePorNomeAsync(AppDbContext ctx, string nome)
    {
        var alvo = NomeNormalizado(nome);
        if (alvo.Length == 0) return null;
        var primeiro = alvo.Split(' ')[0];
        var candidatos = (await ctx.Clientes.AsNoTracking()
                .Where(c => EF.Functions.ILike(c.Nome, $"%{primeiro}%"))
                .Select(c => new { c.Nome, c.Cpf }).ToListAsync())
            .Where(c => NomeNormalizado(c.Nome) == alvo)
            .Select(c => DocumentoFiscal.SomenteDigitos(c.Cpf))
            .Where(d => DocumentoFiscal.CpfValido(d) || DocumentoFiscal.CnpjValido(d))
            .Distinct().ToList();
        return candidatos.Count == 1 ? candidatos[0] : null;
    }

    private static string DescreverExtrato(ImportacaoExtrato imp)
    {
        var partes = new List<string> { "Comissões" };
        if (imp.NumeroExtrato is not null) partes.Add($"extrato nº {imp.NumeroExtrato}");
        var seguradora = imp.Seguradora?.Nome ?? imp.SeguradoraLida;
        if (seguradora is not null) partes.Add(seguradora);
        if (imp.PeriodoDe is { } de && imp.PeriodoAte is { } ate) partes.Add($"período {de:dd/MM/yyyy} a {ate:dd/MM/yyyy}");
        return string.Join(" · ", partes);
    }

    private static string Juntar(params string?[] partes) =>
        string.Join(Environment.NewLine, partes.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
}
