using System.Data;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using ExcelDataReader;
using Microsoft.EntityFrameworkCore;

namespace AnalistaPalmaseg.Core.Services;

public class RelatorioRenovacaoService(IDbContextFactory<AppDbContext> contextFactory, ClienteService clienteService)
{
    public async Task<int> ImportarAsync(string caminhoArquivo)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        DataSet dataSet;
        using (var stream = File.Open(caminhoArquivo, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var reader = ExcelReaderFactory.CreateReader(stream);
            dataSet = reader.AsDataSet(new ExcelDataSetConfiguration
            {
                ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = false }
            });
            reader.Dispose();
        }

        var table = dataSet.Tables[0];
        if (table.Rows.Count < 2) return 0;

        // Mapeia nomes de coluna -> índice a partir da linha de cabeçalho (linha 0)
        var colIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < table.Columns.Count; c++)
        {
            var nome = table.Rows[0][c]?.ToString()?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(nome) && !colIdx.ContainsKey(nome))
                colIdx[nome] = c;
        }

        var agora = DateTime.Now;
        var origem = Path.GetFileName(caminhoArquivo);
        var registros = new List<RelatorioRenovacao>();

        for (int r = 1; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var proposta = S(row, "PROPOSTA");
            if (string.IsNullOrWhiteSpace(proposta)) continue;

            registros.Add(new RelatorioRenovacao
            {
                Proposta          = proposta,
                Apolice           = S(row, "APÓLICE"),
                PedidoEndosso     = S(row, "PEDIDO ENDOSSO"),
                Endosso           = S(row, "ENDOSSO"),
                Status            = S(row, "STATUS"),
                TipoRecebimento   = S(row, "TIPO DO RECEBIMENTO"),
                Emissao           = Dt(row, "EMISSÃO"),
                VigenciaInicial   = Dt(row, "VIGÊNCIA INICIAL"),
                VigenciaFinal     = Dt(row, "VIGÊNCIA FINAL"),
                Transmissao       = Dt(row, "TRANSMISSÃO"),
                DataControle      = Dt(row, "DATA CONTROLE"),
                Comissao          = Dec(row, "COMISSÃO"),
                ComissaoGerada    = Dec(row, "COMISSÃO GERADA"),
                // Para renovação/projeção, valores de fatura são somados ao prêmio (mesmo tipo).
                LiquidoFatura     = 0m,
                PremioLiquido     = Dec(row, "PRÊMIO LÍQUIDO") + Dec(row, "LÍQUIDO FATURA"),
                PremioTotal       = Dec(row, "PRÊMIO TOTAL") + Dec(row, "TOTAL FATURA"),
                TotalFatura       = 0m,
                ComissaoAdicional = Dec(row, "COMISSÃO ADICIONAL"),
                PremioAdicional   = Dec(row, "PRÊMIO ADICIONAL"),
                PremioCusto       = Dec(row, "PRÊMIO CUSTO"),
                Iof               = Dec(row, "IOF"),
                NumeroParcelas    = Num(row, "NÚMERO DE PARCELAS"),
                ValorParcelas     = Dec(row, "VALOR PARCELAS"),
                FormaPagamento    = S(row, "FORMA DE PAGAMENTO"),
                Seguradora        = S(row, "SEGURADORA"),
                Ramo              = S(row, "RAMO"),
                SeguradoraAnterior = S(row, "SEGURADORA ANTERIOR"),
                NegocioCorretora  = S(row, "NEGÓCIO CORRETORA"),
                CodigoDocumento   = S(row, "CÓDIGO DOCUMENTO"),
                VendedorPrincipal = S(row, "VENDEDOR PRINCIPAL"),
                Produto           = S(row, "PRODUTO"),
                QuantidadeSinistros = Num(row, "QUANTIDADE DE SINISTROS"),
                FranquiaApolice   = Dec(row, "FRANQUIA DA APÓLICE"),
                QuantidadeEndossos = Num(row, "QUANTIDADE DE ENDOSSOS"),
                ObservacaoDocumento = S(row, "OBSERVAÇÃO DOCUMENTO"),
                NomeCliente       = S(row, "NOME DO CLIENTE"),
                Nascimento        = Dt(row, "NASCIMENTO"),
                Sexo              = S(row, "SEXO"),
                EstadoCivil       = S(row, "ESTADO CIVIL"),
                DocumentoPrincipal = S(row, "DOCUMENTO PRINCIPAL"),
                ClienteDesde      = Dt(row, "CLIENTE DESDE"),
                Profissao         = S(row, "PROFISSÃO"),
                Prefixo1          = S(row, "PREFIXO1"),
                Telefone1         = S(row, "TELEFONE1"),
                Prefixo2          = S(row, "PREFIXO2"),
                Telefone2         = S(row, "TELEFONE2"),
                Prefixo3          = S(row, "PREFIXO3"),
                Telefone3         = S(row, "TELEFONE3"),
                Email1            = S(row, "E-MAIL1"),
                Email2            = S(row, "E-MAIL2"),
                Cep               = S(row, "CEP"),
                Endereco          = S(row, "ENDEREÇO"),
                NumeroEndereco    = S(row, "NÚMERO"),
                Complemento       = S(row, "COMPLEMENTO"),
                Bairro            = S(row, "BAIRRO"),
                Cidade            = S(row, "CIDADE"),
                Estado            = S(row, "ESTADO"),
                Banco             = S(row, "BANCO"),
                Agencia           = S(row, "AGÊNCIA"),
                Conta             = S(row, "CONTA"),
                Falecido          = S(row, "FALECIDO"),
                Observacao        = S(row, "OBSERVAÇÃO"),
                Pasta             = S(row, "PASTA"),
                DescricaoItem     = S(row, "DESCRIÇÃO DO ITEM"),
                StatusItem        = S(row, "STATUS DO ITEM"),
                CodigoFipe        = S(row, "CÓDIGO FIPE"),
                Combustivel       = S(row, "COMBUSTÍVEL"),
                Modelo            = S(row, "MODELO"),
                Fabricante        = S(row, "FABRICANTE"),
                Categoria         = S(row, "CATEGORIA"),
                Chassi            = S(row, "CHASSI"),
                Placa             = S(row, "PLACA"),
                AnoFabricacao     = NulNum(row, "ANO DE FABRICAÇÃO"),
                AnoModelo         = NulNum(row, "ANO DO MODELO"),
                Renavam           = S(row, "RENAVAM"),
                Cor               = S(row, "COR"),
                Bonus             = S(row, "BÔNUS"),
                ValorDeterminado  = NulDec(row, "VALOR DETERMINADO"),
                CepPernoite       = S(row, "CEP PERNOITE"),
                Financiado        = S(row, "FINANCIADO"),
                ZeroKm            = S(row, "ZERO KM"),
                DanosMateriasPremio     = Dec(row, "DANOS MATERIAIS PREMIO"),
                DanosMaterialLmi        = Dec(row, "DANOS MATERIAIS LMI"),
                DanosMaterialFranquia   = Dec(row, "DANOS MATERIAIS FRANQUIA"),
                DanosMoraisPremio       = Dec(row, "DANOS MORAIS PREMIO"),
                DanosMoraisLmi          = Dec(row, "DANOS MORAIS LMI"),
                DanosMoraisFranquia     = Dec(row, "DANOS MORAIS FRANQUIA"),
                DanosCorporaisPremio    = Dec(row, "DANOS CORPORAIS PREMIO"),
                DanosCorporaisLmi       = Dec(row, "DANOS CORPORAIS LMI"),
                DanosCorporaisFranquia  = Dec(row, "DANOS CORPORAIS FRANQUIA"),
                AcidentesPassageiroPremio   = Dec(row, "ACIDENTES PASSAGEIRO PREMIO"),
                AcidentesPassageiroLmi      = Dec(row, "ACIDENTES PASSAGEIRO LMI"),
                AcidentesPassageiroFranquia = Dec(row, "ACIDENTES PASSAGEIRO FRANQUIA"),
                ImportadoEm  = agora,
                ArquivoOrigem = origem
            });
        }

        // Deduplica por Código Documento (mantém última ocorrência), evitando violação do índice
        // único quando a planilha contém linhas repetidas com o mesmo código. Não usamos Proposta
        // aqui porque a seguradora pode reaproveitar o mesmo número de proposta/apólice em
        // registros diferentes (ex.: itens/ramos distintos do mesmo cliente) — o Código Documento
        // é o único campo que identifica cada registro de forma inequívoca.
        var registrosPorProposta = registros
            .GroupBy(r => r.CodigoDocumento)
            .Select(g => g.Last())
            .ToList();

        var codigosDocumento = registrosPorProposta
            .Select(r => r.CodigoDocumento)
            .ToList();

        await using var context = await contextFactory.CreateDbContextAsync();

        var existentes = await context.RelatorioRenovacoes
            .Where(r => codigosDocumento.Contains(r.CodigoDocumento))
            .ToDictionaryAsync(r => r.CodigoDocumento!);

        int inseridos = 0;
        foreach (var reg in registrosPorProposta)
        {
            if (reg.CodigoDocumento != null && existentes.TryGetValue(reg.CodigoDocumento, out var existing))
            {
                // Preserva campos editados manualmente antes de sobrescrever com dados da planilha
                var novoProdutor             = existing.NovoProdutor;
                var motivoSituacao           = existing.MotivoSituacao;
                var observacao               = existing.Observacao;
                var situacaoAcompanhamento   = existing.SituacaoAcompanhamento;
                var fechamentoSeguradora     = existing.FechamentoSeguradora;
                var fechamentoObservacao     = existing.FechamentoObservacao;
                var fechamentoPremioLiquido  = existing.FechamentoPremioLiquido;
                var fechamentoPremioTotal    = existing.FechamentoPremioTotal;
                var fechamentoFormaPagamento = existing.FechamentoFormaPagamento;
                var fechamentoComissao       = existing.FechamentoComissao;
                var fechamentoParcelamento   = existing.FechamentoParcelamento;
                var fechamentoAssinatura     = existing.FechamentoAssinatura;
                var assinaturaFeita          = existing.AssinaturaFeita;
                var seguroEmitido            = existing.SeguroEmitido;
                var enviadoAssinatura        = existing.EnviadoAssinatura;
                var percentualComissaoMinimo = existing.PercentualComissaoMinimo;
                var preposto                 = existing.Preposto;

                // SetValues copia todos os campos, incluindo Id. Para evitar que o EF marque
                // a chave primária como modificada (o que lança InvalidOperationException),
                // forçamos o mesmo Id antes da chamada — assim o valor "copiado" não muda.
                reg.Id = existing.Id;
                context.Entry(existing).CurrentValues.SetValues(reg);

                existing.NovoProdutor             = novoProdutor;
                existing.MotivoSituacao           = motivoSituacao;
                existing.Observacao               = observacao;
                existing.SituacaoAcompanhamento   = situacaoAcompanhamento;
                existing.FechamentoSeguradora     = fechamentoSeguradora;
                existing.FechamentoObservacao     = fechamentoObservacao;
                existing.FechamentoPremioLiquido  = fechamentoPremioLiquido;
                existing.FechamentoPremioTotal    = fechamentoPremioTotal;
                existing.FechamentoFormaPagamento = fechamentoFormaPagamento;
                existing.FechamentoComissao       = fechamentoComissao;
                existing.FechamentoParcelamento   = fechamentoParcelamento;
                existing.FechamentoAssinatura     = fechamentoAssinatura;
                existing.AssinaturaFeita          = assinaturaFeita;
                existing.SeguroEmitido            = seguroEmitido;
                existing.EnviadoAssinatura        = enviadoAssinatura;
                existing.PercentualComissaoMinimo = percentualComissaoMinimo;
                existing.Preposto                 = preposto;
            }
            else
            {
                context.RelatorioRenovacoes.Add(reg);
                inseridos++;
            }
        }

        await context.SaveChangesAsync();

        await clienteService.SincronizarClientesAsync(registrosPorProposta);

        return inseridos;

        // ── helpers ──────────────────────────────────────────────
        string? S(DataRow row, string col)
        {
            if (!colIdx.TryGetValue(col, out var i)) return null;
            var v = row[i]?.ToString()?.Trim();
            return string.IsNullOrEmpty(v) ? null : v;
        }

        DateTime? Dt(DataRow row, string col)
        {
            if (!colIdx.TryGetValue(col, out var i)) return null;
            var val = row[i];
            if (val == null || val == DBNull.Value) return null;
            if (val is DateTime dt) return dt;
            if (val is double d && d > 0) return DateTime.FromOADate(d);
            if (DateTime.TryParse(val.ToString(), out var p)) return p;
            return null;
        }

        decimal Dec(DataRow row, string col)
        {
            if (!colIdx.TryGetValue(col, out var i)) return 0;
            var val = row[i];
            if (val == null || val == DBNull.Value) return 0;
            if (val is decimal dc) return dc;
            if (val is double db) return (decimal)db;
            if (val is bool b) return b ? 1 : 0;
            if (decimal.TryParse(val.ToString(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var p)) return p;
            return 0;
        }

        decimal? NulDec(DataRow row, string col)
        {
            var d = Dec(row, col);
            return d == 0 ? null : d;
        }

        int Num(DataRow row, string col)
        {
            if (!colIdx.TryGetValue(col, out var i)) return 0;
            var val = row[i];
            if (val == null || val == DBNull.Value) return 0;
            if (val is int n) return n;
            if (val is double d) return (int)d;
            if (int.TryParse(val.ToString(), out var p)) return p;
            return 0;
        }

        int? NulNum(DataRow row, string col)
        {
            var n = Num(row, col);
            return n == 0 ? null : n;
        }
    }

    public async Task SalvarEdicaoAsync(RelatorioRenovacao reg)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        // Entidade pode estar sem rastreamento (AsNoTracking); attach + marca só as colunas editáveis
        context.Attach(reg);
        var entry = context.Entry(reg);

        entry.Property(x => x.NovoProdutor).IsModified = true;
        entry.Property(x => x.Observacao).IsModified = true;
        entry.Property(x => x.PercentualComissaoMinimo).IsModified = true;
        entry.Property(x => x.Preposto).IsModified = true;
        await context.SaveChangesAsync();
    }

    public async Task SalvarSituacaoAsync(RelatorioRenovacao reg)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        context.Attach(reg);
        var entry = context.Entry(reg);

        entry.Property(x => x.SituacaoAcompanhamento).IsModified = true;
        entry.Property(x => x.MotivoSituacao).IsModified = true;
        await context.SaveChangesAsync();
    }

    public async Task SalvarStatusAdministrativoAsync(RelatorioRenovacao reg)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        context.Attach(reg);
        var entry = context.Entry(reg);
        entry.Property(x => x.AssinaturaFeita).IsModified = true;
        entry.Property(x => x.SeguroEmitido).IsModified   = true;
        entry.Property(x => x.EnviadoAssinatura).IsModified = true;
        entry.Property(x => x.EmitidoPor).IsModified      = true;
        await context.SaveChangesAsync();
    }

    public async Task SalvarVigenciaAsync(RelatorioRenovacao reg)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        context.Attach(reg);
        var entry = context.Entry(reg);
        entry.Property(x => x.VigenciaInicial).IsModified = true;
        entry.Property(x => x.VigenciaFinal).IsModified   = true;
        await context.SaveChangesAsync();
    }

    public async Task SalvarObservacaoBoletosAsync(int id, string? observacao)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        await context.Database.ExecuteSqlRawAsync(
            "UPDATE \"RelatorioRenovacoes\" SET \"ObservacaoBoletos\" = {0} WHERE \"Id\" = {1}",
            observacao ?? string.Empty, id);
    }

    public async Task SalvarBoletosGeradosAsync(int id, int boletosGerados)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        await context.Database.ExecuteSqlRawAsync(
            "UPDATE \"RelatorioRenovacoes\" SET \"BoletosGerados\" = {0} WHERE \"Id\" = {1}",
            boletosGerados, id);
    }

    public async Task SalvarFechamentoAsync(RelatorioRenovacao reg)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        context.Attach(reg);
        var entry = context.Entry(reg);

        entry.Property(x => x.SituacaoAcompanhamento).IsModified   = true;
        entry.Property(x => x.FechamentoSeguradora).IsModified      = true;
        entry.Property(x => x.FechamentoObservacao).IsModified      = true;
        entry.Property(x => x.FechamentoPremioLiquido).IsModified   = true;
        entry.Property(x => x.FechamentoPremioTotal).IsModified     = true;
        entry.Property(x => x.FechamentoFormaPagamento).IsModified  = true;
        entry.Property(x => x.FechamentoComissao).IsModified        = true;
        entry.Property(x => x.FechamentoParcelamento).IsModified    = true;
        entry.Property(x => x.FechamentoAssinatura).IsModified      = true;
        await context.SaveChangesAsync();
    }

    public async Task SalvarFechamentoInfoAsync(RelatorioRenovacao reg)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        context.Attach(reg);
        var entry = context.Entry(reg);

        entry.Property(x => x.FechamentoSeguradora).IsModified      = true;
        entry.Property(x => x.FechamentoObservacao).IsModified      = true;
        entry.Property(x => x.FechamentoPremioLiquido).IsModified   = true;
        entry.Property(x => x.FechamentoPremioTotal).IsModified     = true;
        entry.Property(x => x.FechamentoFormaPagamento).IsModified  = true;
        entry.Property(x => x.FechamentoComissao).IsModified        = true;
        entry.Property(x => x.FechamentoParcelamento).IsModified    = true;
        entry.Property(x => x.FechamentoAssinatura).IsModified      = true;
        await context.SaveChangesAsync();
    }

    public async Task<Dictionary<string, int>> GetContadorSituacoesAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .AsNoTracking()
            .GroupBy(r => r.SituacaoAcompanhamento)
            .ToDictionaryAsync(g => g.Key, g => g.Count());
    }

    public async Task<(int Total, int AssinaturaOk, int EmitidoOk, decimal PremioTotal)> GetRenPalmaStatsAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var stats = await context.RelatorioRenovacoes
            .AsNoTracking()
            .Where(r => r.SituacaoAcompanhamento == "Ren. Palma")
            .Select(r => new { r.AssinaturaFeita, r.SeguroEmitido, r.FechamentoPremioLiquido })
            .ToListAsync();
        return (
            stats.Count,
            stats.Count(x => x.AssinaturaFeita),
            stats.Count(x => x.SeguroEmitido),
            stats.Sum(x => x.FechamentoPremioLiquido ?? 0));
    }

    // Projeção enxuta para a tela inicial: só os campos necessários aos indicadores,
    // restrita às renovações já atribuídas a um produtor (e a ele, quando informado).
    public async Task<List<RelatorioRenovacao>> GetResumoInicioAsync(string? produtor)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .AsNoTracking()
            .Where(r => r.NovoProdutor != null && r.NovoProdutor != ""
                        && (produtor == null || r.NovoProdutor == produtor))
            .Select(r => new RelatorioRenovacao
            {
                Id = r.Id,
                NomeCliente = r.NomeCliente,
                Ramo = r.Ramo,
                Seguradora = r.Seguradora,
                VigenciaFinal = r.VigenciaFinal,
                NovoProdutor = r.NovoProdutor,
                SituacaoAcompanhamento = r.SituacaoAcompanhamento,
                AssinaturaFeita = r.AssinaturaFeita,
                SeguroEmitido = r.SeguroEmitido,
                FechamentoPremioLiquido = r.FechamentoPremioLiquido
            })
            .ToListAsync();
    }

    public async Task<List<RelatorioRenovacao>> GetRenPalmaAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .AsNoTracking()
            .Where(r => r.SituacaoAcompanhamento == "Ren. Palma")
            .OrderBy(r => r.NovoProdutor).ThenBy(r => r.NomeCliente)
            .ToListAsync();
    }

    public async Task<List<RelatorioRenovacao>> GetParaProdutorAsync(string login)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .AsNoTracking()
            .Where(r => r.NovoProdutor == login)
            .OrderBy(r => r.VigenciaFinal)
            .ToListAsync();
    }

    public async Task<List<RelatorioRenovacao>> GetTodosAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .AsNoTracking()
            .OrderBy(r => r.VigenciaFinal)
            .ToListAsync();
    }

    public async Task<List<RelatorioRenovacao>> FiltrarAsync(
        string? status = null,
        string? seguradora = null,
        string? vendedor = null,
        string? cliente = null,
        DateTime? vigenciaInicio = null,
        DateTime? vigenciaFim = null)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        var q = context.RelatorioRenovacoes.AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
            q = q.Where(r => r.Status == status);

        if (!string.IsNullOrWhiteSpace(seguradora))
            q = q.Where(r => r.Seguradora == seguradora);

        if (!string.IsNullOrWhiteSpace(vendedor))
            q = q.Where(r => r.VendedorPrincipal == vendedor);

        if (!string.IsNullOrWhiteSpace(cliente))
            q = q.Where(r => r.NomeCliente != null && r.NomeCliente.Contains(cliente));

        if (vigenciaInicio.HasValue)
            q = q.Where(r => r.VigenciaFinal >= vigenciaInicio.Value);

        if (vigenciaFim.HasValue)
            q = q.Where(r => r.VigenciaFinal <= vigenciaFim.Value);

        return await q.OrderBy(r => r.VigenciaFinal).ToListAsync();
    }

    public async Task<List<string>> GetStatusDistinctAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .Where(r => r.Status != null)
            .Select(r => r.Status!)
            .Distinct().OrderBy(s => s).ToListAsync();
    }

    public async Task<List<string>> GetSeguradorasDistinctAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .Where(r => r.Seguradora != null)
            .Select(r => r.Seguradora!)
            .Distinct().OrderBy(s => s).ToListAsync();
    }

    public async Task<List<string>> GetRamosDistinctAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .Where(r => r.Ramo != null && r.Ramo != "")
            .Select(r => r.Ramo!)
            .Distinct().OrderBy(s => s).ToListAsync();
    }

    public async Task<List<string>> GetVendedoresDistinctAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .Where(r => r.VendedorPrincipal != null)
            .Select(r => r.VendedorPrincipal!)
            .Distinct().OrderBy(s => s).ToListAsync();
    }

    public async Task<List<string>> GetNovoProdutorDistinctAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.RelatorioRenovacoes
            .Where(r => r.NovoProdutor != null && r.NovoProdutor != "")
            .Select(r => r.NovoProdutor!)
            .Distinct().OrderBy(s => s).ToListAsync();
    }

    public async Task SalvarNovoProdutorEmMassaAsync(IList<RelatorioRenovacao> registros)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        foreach (var reg in registros)
        {
            context.Attach(reg);
            context.Entry(reg).Property(x => x.NovoProdutor).IsModified = true;
        }
        await context.SaveChangesAsync();
    }

    public async Task ExcluirAsync(IList<int> ids)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        await context.RelatorioRenovacoes
            .Where(r => ids.Contains(r.Id))
            .ExecuteDeleteAsync();
    }
}
