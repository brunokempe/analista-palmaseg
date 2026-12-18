using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnalistaPalmaseg.Core.Tests;

/// <summary>
/// Ciclo completo contra um PostgreSQL real, com a Sefin simulada. Só roda com a variável
/// NFSE_TEST_PG (connection string de um servidor de desenvolvimento): cria um banco descartável e apaga no fim.
/// </summary>
public sealed class FilaIntegracaoTests : IAsyncLifetime
{
    private readonly string? _baseConn = Environment.GetEnvironmentVariable("NFSE_TEST_PG");
    private string _conn = "";
    private string _banco = "";
    private IDbContextFactory<AppDbContext> _factory = null!;
    private readonly FakeSefin _fake = new();

    private sealed class Factory(string conn) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(conn).Options);
    }

    /// <summary>Simula Sefin/ADN: autoriza, rejeita ou falha conforme o modo.</summary>
    private sealed class FakeSefin : HttpMessageHandler
    {
        public string Modo = "ok";
        public int Emissoes;
        public List<string> Caminhos = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var path = req.RequestUri!.AbsolutePath;
            lock (Caminhos) Caminhos.Add($"{req.Method} {path}");
            if (path.StartsWith("/danfse/"))
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4 teste")) };
            if (path.Contains("/dps/")) return new(HttpStatusCode.NotFound);
            if (path.EndsWith("/eventos"))
                return Json(HttpStatusCode.Created, $$"""{"eventoXmlGZipB64":"{{AssinaturaXml.GzipBase64("<evento/>")}}"}""");

            var corpo = await req.Content!.ReadAsStringAsync(ct);
            Assert.Contains("dpsXmlGZipB64", corpo);
            Interlocked.Increment(ref Emissoes);
            return Modo switch
            {
                "rejeita" => Json(HttpStatusCode.BadRequest, """{"erros":[{"codigo":"E0078","descricao":"xMotivo obrigatório"}]}"""),
                "fora" => new(HttpStatusCode.ServiceUnavailable),
                _ => Json(HttpStatusCode.Created, Autorizada()),
            };
        }

        private int _n = 548;
        private string Autorizada()
        {
            var n = Interlocked.Increment(ref _n);
            var chave = n.ToString().PadLeft(50, '3');
            var xml = $"<NFSe xmlns=\"{DpsXmlBuilder.Namespace}\"><infNFSe><nNFSe>{n}</nNFSe><dhProc>2026-12-09T09:47:00-03:00</dhProc></infNFSe></NFSe>";
            return $$"""{"chaveAcesso":"{{chave}}","nfseXmlGZipB64":"{{AssinaturaXml.GzipBase64(xml)}}"}""";
        }

        private static HttpResponseMessage Json(HttpStatusCode s, string c) =>
            new(s) { Content = new StringContent(c, Encoding.UTF8, "application/json") };
    }

    public async Task InitializeAsync()
    {
        if (_baseConn is null) return;
        _banco = $"nfse_teste_{Guid.NewGuid():N}"[..30];
        _conn = new NpgsqlConnectionStringBuilder(_baseConn) { Database = _banco }.ConnectionString;
        _factory = new Factory(_conn);
        await using var ctx = _factory.CreateDbContext();
        await ctx.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_baseConn is null) return;
        NpgsqlConnection.ClearAllPools();
        var adm = new NpgsqlConnectionStringBuilder(_baseConn) { Database = "postgres" }.ConnectionString;
        await using var c = new NpgsqlConnection(adm);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_banco} WITH (FORCE)", c);
        await cmd.ExecuteNonQueryAsync();
    }

    private (NotaFiscalService Notas, EmissorNfseService Emissores, CadastroNfseService Cadastro) Servicos()
    {
        var opts = new NfseOptions { ChaveMestra = ChaveFixa };
        var protetor = new ProtetorSegredos(opts);
        var emissores = new EmissorNfseService(_factory, protetor);
        var notas = new NotaFiscalService(_factory, emissores, new SefinClient(_ => _fake),
            new ValidadorSchemaNfse(opts), opts, new NfseFilaSinal());
        return (notas, emissores, new CadastroNfseService(_factory));
    }

    private static readonly string ChaveFixa = ProtetorSegredos.GerarChave();

    private async Task<PedidoEmissao> PrepararAsync()
    {
        var (_, emissores, cadastro) = Servicos();
        var emissor = await emissores.SalvarAsync(new EmissorNfse
        {
            Cnpj = CertificadoTeste.CnpjTeste, RazaoSocial = "EMPRESA TESTE", CodigoMunicipioIbge = "3548906",
            SerieDps = "1", ProximoNumeroDps = 546,
        });
        await emissores.SalvarCertificadoAsync(emissor.Id, CertificadoTeste.GerarPfx(), CertificadoTeste.Senha, "teste");
        var hoje = DateTime.Today;
        await emissores.SalvarAliquotaAsync(emissor.Id, hoje.Year, hoje.Month, 2m, 1m, "teste");
        var servico = await cadastro.SalvarServicoAsync(new ServicoNfse
            { EmissorId = emissor.Id, Nome = "Corretagem", CodigoTributacaoNacional = "100101", DescricaoPadrao = "Comissão" });
        var tomador = await cadastro.SalvarTomadorAsync(new Tomador { Documento = "529.982.247-25", Nome = "FULANO DE TESTE" });
        return new PedidoEmissao(emissor.Id, servico.Id, tomador.Id, hoje, 215.96m, 0m, false, "Comissão apólice 15266014 / 0");
    }

    [SkippableFact]
    public async Task Emite_autoriza_e_baixa_danfse()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, _, _) = Servicos();

        var nota = await notas.EmitirAsync(pedido, "teste");
        Assert.Equal(StatusNota.NaFila, nota.Status);
        Assert.Equal(546, nota.NumeroDps);
        Assert.Equal(2.16m, nota.TributosEstimados);

        Assert.True(await notas.ProcessarProximaAsync());
        Assert.False(await notas.ProcessarProximaAsync());

        var lida = (await notas.GetAsync(nota.Id))!;
        Assert.Equal(StatusNota.Autorizada, lida.Status);
        Assert.Equal("549", lida.NumeroNfse);
        Assert.NotNull(lida.XmlDps);
        Assert.Contains("<Signature", lida.XmlDps);
        Assert.NotNull(lida.DanfsePdf);

        var ev = await notas.CancelarAsync(nota.Id, "1", "Erro no valor da comissão informada", "teste");
        Assert.Equal(StatusEventoNfse.Registrado, ev.Status);
        Assert.Equal(StatusNota.Cancelada, (await notas.GetAsync(nota.Id))!.Status);
    }

    [SkippableFact]
    public async Task Rejeicao_corrige_e_reenvia_com_mesmo_numero()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, _, _) = Servicos();

        _fake.Modo = "rejeita";
        var nota = await notas.EmitirAsync(pedido, "teste");
        await notas.ProcessarProximaAsync();
        var rejeitada = (await notas.GetAsync(nota.Id))!;
        Assert.Equal(StatusNota.Rejeitada, rejeitada.Status);
        Assert.Equal("E0078", rejeitada.CodigoRejeicao);

        _fake.Modo = "ok";
        var corrigida = await notas.CorrigirEReenviarAsync(nota.Id, pedido with { ValorServico = 200m }, "teste");
        Assert.Equal(nota.NumeroDps, corrigida.NumeroDps);
        await notas.ProcessarProximaAsync();
        Assert.Equal(StatusNota.Autorizada, (await notas.GetAsync(nota.Id))!.Status);
    }

    [SkippableFact]
    public async Task Falha_transitoria_reagenda_e_consulta_antes_de_reenviar()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, _, _) = Servicos();

        _fake.Modo = "fora";
        var nota = await notas.EmitirAsync(pedido, "teste");
        await notas.ProcessarProximaAsync();
        var lida = (await notas.GetAsync(nota.Id))!;
        Assert.Equal(StatusNota.NaFila, lida.Status);
        Assert.NotNull(lida.ProximaTentativaEm);
        Assert.False(await notas.ProcessarProximaAsync()); // ainda no backoff

        await using (var ctx = _factory.CreateDbContext())
            await ctx.NotasFiscaisServico.Where(n => n.Id == nota.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ProximaTentativaEm, (DateTime?)null));
        _fake.Modo = "ok";
        Assert.True(await notas.ProcessarProximaAsync());
        Assert.Equal(StatusNota.Autorizada, (await notas.GetAsync(nota.Id))!.Status);
        Assert.Contains(_fake.Caminhos, c => c.Contains("/dps/"));
    }

    [SkippableFact]
    public async Task Numeracao_nao_repete_em_paralelo()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var tarefas = Enumerable.Range(0, 10).Select(_ => Servicos().Notas.EmitirAsync(pedido, "teste"));
        var emitidas = await Task.WhenAll(tarefas);
        Assert.Equal(10, emitidas.Select(n => n.NumeroDps).Distinct().Count());

        var processadas = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            var s = Servicos().Notas; var n = 0;
            while (await s.ProcessarProximaAsync()) n++;
            return n;
        }));
        Assert.Equal(10, processadas.Sum());
        Assert.Equal(10, _fake.Emissoes);
    }

    [SkippableFact]
    public async Task Substituicao_marca_original()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, _, _) = Servicos();
        var original = await notas.EmitirAsync(pedido, "teste");
        await notas.ProcessarProximaAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            notas.SubstituirAsync(original.Id, pedido, "99", null, "teste"));
        var nova = await notas.SubstituirAsync(original.Id, pedido with { ValorServico = 210m }, "99",
            "Valor da comissão estava errado", "teste");
        await notas.ProcessarProximaAsync();

        Assert.Equal(StatusNota.Autorizada, (await notas.GetAsync(nova.Id))!.Status);
        var orig = (await notas.GetAsync(original.Id))!;
        Assert.Equal(StatusNota.Substituida, orig.Status);
        Assert.Contains(orig.Eventos, e => e.Tipo == TipoEventoNfse.CancelamentoPorSubstituicao);
    }

    [SkippableFact]
    public async Task Emissao_bloqueada_sem_aliquota_do_mes()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, _, _) = Servicos();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            notas.EmitirAsync(pedido with { Competencia = DateTime.Today.AddMonths(-2) }, "teste"));
        Assert.Contains("Alíquota", ex.Message);
    }

    // ── Fase 2: consultas e visão geral ───────────────────────────────

    /// <summary>2 autorizadas e 1 cancelada no mês, 1 autorizada no mês anterior, 1 rejeitada.</summary>
    private async Task<(PedidoEmissao Pedido, int RejeitadaId, int SeguradoraTomadorId)> MontarCenarioAsync()
    {
        var pedido = await PrepararAsync();
        var (notas, emissores, cadastro) = Servicos();
        var anterior = DateTime.Today.AddMonths(-1);
        await emissores.SalvarAliquotaAsync(pedido.EmissorId, anterior.Year, anterior.Month, 5m, 1m, "teste");
        var seguradora = await cadastro.SalvarTomadorAsync(new Tomador { Documento = "11444777000161", Nome = "SEGURADORA DE TESTE S.A." });

        async Task<int> Emitir(PedidoEmissao p)
        {
            var n = await notas.EmitirAsync(p, "teste");
            await notas.ProcessarProximaAsync();
            return n.Id;
        }
        await Emitir(pedido);                                                         // 215,96 · ISS 2% = 4,32
        await Emitir(pedido with { TomadorId = seguradora.Id, ValorServico = 100m, IssRetido = true }); // ISS retido 2,00
        var cancelada = await Emitir(pedido with { ValorServico = 50m });
        await notas.CancelarAsync(cancelada, "1", "Erro no valor da comissão informada", "teste");
        await Emitir(pedido with { Competencia = anterior, ValorServico = 80m });
        _fake.Modo = "rejeita";
        var rejeitada = await Emitir(pedido with { ValorServico = 11.62m });
        _fake.Modo = "ok";
        return (pedido, rejeitada, seguradora.Id);
    }

    [SkippableFact]
    public async Task Painel_resume_mes_serie_e_pendencias()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var (pedido, rejeitada, _) = await MontarCenarioAsync();
        var consulta = new ConsultaNfseService(_factory);
        var hoje = DateTime.Today;

        var painel = await consulta.GetPainelAsync(pedido.EmissorId, hoje, agora: new DateTime(hoje.Year, hoje.Month, 26, 10, 0, 0));

        Assert.Equal(2, painel.MesAtual.QtdeAutorizadas);
        Assert.Equal(315.96m, painel.MesAtual.ValorAutorizado);
        Assert.Equal(4.32m, painel.MesAtual.IssAPagar);
        Assert.Equal(2.00m, painel.MesAtual.IssRetido);
        Assert.Equal(1, painel.MesAtual.QtdeCanceladas);
        Assert.Equal(50m, painel.MesAtual.ValorCancelado);
        Assert.Equal(1, painel.MesAnterior.QtdeAutorizadas);
        Assert.Equal(80m, painel.MesAnterior.ValorAutorizado);

        Assert.Equal(12, painel.Ultimos12Meses.Count);
        Assert.Equal(2, painel.Ultimos12Meses[^1].Qtde);
        Assert.Equal(1, painel.Ultimos12Meses[^2].Qtde);
        Assert.Equal(0, painel.Fila.NaFila);

        var rej = Assert.Single(painel.Pendencias, p => p.Tipo == TipoPendencia.NotaRejeitada);
        Assert.Equal(rejeitada, rej.NotaId);
        Assert.Contains("E0078", rej.Detalhe);
        Assert.Equal(GravidadePendencia.Bloqueio, painel.Pendencias[0].Gravidade);
        // Dia 26 sem alíquota do mês seguinte → aviso.
        Assert.Contains(painel.Pendencias, p => p.Tipo == TipoPendencia.AliquotaProximoMesAusente);
        Assert.DoesNotContain(painel.Pendencias, p => p.Tipo == TipoPendencia.AliquotaAusente);
    }

    [SkippableFact]
    public async Task Busca_filtra_por_status_texto_numero_e_competencia()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var (pedido, _, _) = await MontarCenarioAsync();
        var consulta = new ConsultaNfseService(_factory);
        var hoje = DateTime.Today;

        Assert.Equal(5, (await consulta.BuscarAsync(new FiltroNotas(pedido.EmissorId))).Count);
        Assert.Equal(4, (await consulta.BuscarAsync(new FiltroNotas(CompetenciaDe: hoje, CompetenciaAte: hoje))).Count);
        Assert.Equal(3, (await consulta.BuscarAsync(new FiltroNotas(Status: [StatusNota.Autorizada]))).Count);
        Assert.Equal(StatusNota.Rejeitada,
            Assert.Single(await consulta.BuscarAsync(new FiltroNotas(Status: [StatusNota.Rejeitada, StatusNota.Erro]))).Status);

        var seguradora = Assert.Single(await consulta.BuscarAsync(new FiltroNotas(Busca: "seguradora")));
        Assert.Equal(100m, seguradora.ValorServico);
        Assert.Null(seguradora.XmlDps); // projeção leve
        Assert.Single(await consulta.BuscarAsync(new FiltroNotas(Busca: "11.444.777/0001-61")));
        // Número procura NFS-e e DPS ao mesmo tempo: pode trazer mais de uma, mas a certa está lá.
        Assert.Contains(await consulta.BuscarAsync(new FiltroNotas(Busca: seguradora.NumeroNfse)), n => n.Id == seguradora.Id);
        Assert.Contains(await consulta.BuscarAsync(new FiltroNotas(Busca: seguradora.NumeroDps!.Value.ToString())), n => n.Id == seguradora.Id);
        Assert.Single(await consulta.BuscarAsync(new FiltroNotas(Busca: seguradora.ChaveAcesso)));
        Assert.Empty(await consulta.BuscarAsync(new FiltroNotas(Busca: "ninguem")));
    }

    // ── Fase 3: importação de extrato ─────────────────────────────────

    private sealed class ExtratorFalso(ExtratoLido resultado) : IExtratorExtrato
    {
        public int Chamadas;
        public Task<ExtratoLido> LerAsync(byte[] pdf, CancellationToken ct = default)
        {
            Chamadas++;
            return Task.FromResult(resultado);
        }
    }

    private static ExtratoLido ExtratoTeste(decimal? totalImpresso = 315.96m) => new(
        "PORTO SEGURO CIA DE SEGUROS GERAIS", "11444777000161", "000123", null,
        new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), totalImpresso,
        [
            new LinhaExtratoLida("FULANO DE TESTE", "52998224725", "0531.12.345678", "0", null, "1/10", "Auto", 1000m, 20m, 215.96m),
            new LinhaExtratoLida("CICLANO DE TESTE", null, "99887766", null, null, "1/1", "Residencial", 500m, 20m, 100m),
            new LinhaExtratoLida("ESTORNO DE TESTE", null, null, null, null, null, null, null, null, -20m),
        ],
        []);

    private static readonly byte[] PdfFalso = "%PDF-1.4 extrato de teste"u8.ToArray();

    private async Task<(ImportacaoExtratoService Servico, ExtratorFalso Extrator, PedidoEmissao Pedido)> PrepararImportacaoAsync(
        ExtratoLido? lido = null)
    {
        var pedido = await PrepararAsync();
        await using (var ctx = _factory.CreateDbContext())
        {
            ctx.Seguradoras.Add(new Seguradora { Nome = "Porto", Cnpj = "11444777000161", Ativo = true });
            var imp = new ImportacaoApolice { ImportadoEm = DateTime.Now, ArquivoOrigem = "teste.xlsx" };
            imp.Apolices.Add(new Apolice { NumeroApolice = "053112345678", Segurado = "FULANO DE TESTE", Seguradora = "Porto",
                Ramo = "Auto", DataVencimentoPagamento = DateOnly.FromDateTime(DateTime.Today) });
            ctx.ImportacoesApolice.Add(imp);
            ctx.SeguroNovos.Add(new SeguroNovo { Segurado = "Ciclano de Teste", Cia = "Porto Seguro" });
            ctx.Clientes.Add(new Cliente { Nome = "CICLANO DE TESTE", Cpf = "111.444.777-35" });
            await ctx.SaveChangesAsync();
        }
        var (notas, _, cadastro) = Servicos();
        var extrator = new ExtratorFalso(lido ?? ExtratoTeste());
        return (new ImportacaoExtratoService(_factory, extrator, cadastro, notas), extrator, pedido);
    }

    [SkippableFact]
    public async Task Importa_confere_vincula_e_bloqueia_duplicado()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var (servico, extrator, pedido) = await PrepararImportacaoAsync();

        var imp = await servico.ImportarAsync(pedido.EmissorId, PdfFalso, @"C:\temp\extrato.pdf", DateTime.Today, "teste");
        Assert.Equal("extrato.pdf", imp.NomeArquivo);
        Assert.NotNull(imp.SeguradoraId);                      // achada pelo CNPJ
        Assert.Equal(295.96m, imp.TotalLido);
        Assert.False(imp.TotalConfere);                         // impresso 315,96 x lido 295,96
        Assert.Contains("estornos", imp.AvisosLeitura);
        Assert.False(imp.Itens[2].Selecionado);                 // estorno começa desmarcado
        Assert.StartsWith("Apólice 053112345678", imp.Itens[0].Vinculo); // pelo número, ignorando pontuação
        Assert.StartsWith("Seguro novo", imp.Itens[1].Vinculo);           // pelo nome do segurado
        Assert.Null(imp.Itens[2].Vinculo);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            servico.ImportarAsync(pedido.EmissorId, PdfFalso, "outro-nome.pdf", DateTime.Today, "teste"));
        Assert.Contains("já foi importado", ex.Message);
        Assert.Equal(1, extrator.Chamadas);                     // duplicado nem chega a chamar a IA

        // Mesmo número de extrato em outro arquivo: importa, mas avisa.
        var outro = await servico.ImportarAsync(pedido.EmissorId, "%PDF-1.4 reimpresso"u8.ToArray(), "x.pdf", DateTime.Today, "teste");
        Assert.Contains("já foi importado", outro.AvisosLeitura);

        var historico = await servico.GetHistoricoAsync(pedido.EmissorId);
        Assert.Equal(2, historico.Count);
        Assert.Equal(3, historico[0].QtdeItens);
    }

    [SkippableFact]
    public async Task Emite_agrupada_na_seguradora_e_nao_duplica()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var (servico, _, pedido) = await PrepararImportacaoAsync();
        var (notas, _, _) = Servicos();
        var imp = await servico.ImportarAsync(pedido.EmissorId, PdfFalso, "extrato.pdf", DateTime.Today, "teste");
        await servico.SalvarRevisaoAsync(imp.Id, imp.SeguradoraId, DateTime.Today, ModoEmissaoExtrato.AgrupadaNaSeguradora,
            "Rodapé de teste", []);

        var r = await servico.EmitirAsync(imp.Id, pedido.ServicoId, "teste");
        Assert.Equal(1, r.NotasEnfileiradas);
        Assert.Empty(r.Problemas);

        var lida = (await servico.GetAsync(imp.Id))!;
        Assert.Equal(StatusImportacaoExtrato.Emitida, lida.Status);
        var notaId = lida.Itens[0].NotaId!.Value;
        Assert.Equal(notaId, lida.Itens[1].NotaId);
        Assert.Null(lida.Itens[2].NotaId);
        var nota = (await notas.GetAsync(notaId))!;
        Assert.Equal(315.96m, nota.ValorServico);              // 215,96 + 100 (estorno desmarcado)
        Assert.Equal("11444777000161", nota.Tomador!.Documento);
        Assert.Contains("extrato nº 000123", nota.Descricao);
        Assert.Contains("Rodapé de teste", nota.Descricao);
        Assert.Equal($"EXTRATO:{imp.Id}", nota.ReferenciaExterna);

        var de_novo = await servico.EmitirAsync(imp.Id, pedido.ServicoId, "teste");
        Assert.Equal(0, de_novo.NotasEnfileiradas);
        Assert.Single(await notas.GetRecentesAsync(pedido.EmissorId));
    }

    [SkippableFact]
    public async Task Emite_uma_por_segurado_usando_cpf_do_cadastro()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var (servico, _, pedido) = await PrepararImportacaoAsync();
        var imp = await servico.ImportarAsync(pedido.EmissorId, PdfFalso, "extrato.pdf", DateTime.Today, "teste");
        // Marca o estorno para ver que ele é recusado na emissão por segurado.
        var edicoes = imp.Itens.Select(i => new EdicaoItemExtrato(i.Id, true, i.Segurado, i.DocumentoSegurado, i.ValorComissao)).ToList();
        await servico.SalvarRevisaoAsync(imp.Id, imp.SeguradoraId, DateTime.Today, ModoEmissaoExtrato.UmaPorSegurado, null, edicoes);

        var r = await servico.EmitirAsync(imp.Id, pedido.ServicoId, "teste");
        Assert.Equal(2, r.NotasEnfileiradas);                  // Fulano (CPF no extrato) e Ciclano (CPF pelo cadastro de clientes)
        var problema = Assert.Single(r.Problemas);
        Assert.Contains("ESTORNO", problema);

        var lida = (await servico.GetAsync(imp.Id))!;
        Assert.Equal(StatusImportacaoExtrato.EmRevisao, lida.Status); // estorno marcado e sem nota
        Assert.NotEqual(lida.Itens[0].NotaId, lida.Itens[1].NotaId);
        var notaCiclano = (await Servicos().Notas.GetAsync(lida.Itens[1].NotaId!.Value))!;
        Assert.Equal("11144477735", notaCiclano.Tomador!.Documento);
        Assert.Contains("Apólice 99887766", notaCiclano.Descricao);

        // Desmarcar o estorno fecha a importação sem emitir de novo.
        await servico.SalvarRevisaoAsync(imp.Id, imp.SeguradoraId, DateTime.Today, ModoEmissaoExtrato.UmaPorSegurado, null,
            [new EdicaoItemExtrato(lida.Itens[2].Id, false, lida.Itens[2].Segurado, null, -20m)]);
        var fim = await servico.EmitirAsync(imp.Id, pedido.ServicoId, "teste");
        Assert.Equal(0, fim.NotasEnfileiradas);
        Assert.Equal(StatusImportacaoExtrato.Emitida, (await servico.GetAsync(imp.Id))!.Status);
    }

    // ── Fase 4: acessos, auditoria e pacote do contador ──────────────

    private async Task<Usuario> CriarUsuarioAsync(string login, TipoAcesso tipo)
    {
        await using var ctx = _factory.CreateDbContext();
        var u = new Usuario { Login = login, SenhaHash = "x", TipoAcesso = tipo };
        ctx.Usuarios.Add(u);
        await ctx.SaveChangesAsync();
        return u;
    }

    [SkippableFact]
    public async Task Auditoria_registra_quem_fez_cada_acao()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, emissores, _) = Servicos();
        var auditoria = new AuditoriaNfseService(_factory);

        var nota = await notas.EmitirAsync(pedido, "ana");
        await notas.ProcessarProximaAsync();
        await notas.CancelarAsync(nota.Id, "1", "Erro no valor da comissão informada", "bia");

        var daNota = await auditoria.BuscarAsync(new FiltroAuditoria(NotaId: nota.Id));
        Assert.Equal(
            [AcaoAuditoriaNfse.NotaCancelada, AcaoAuditoriaNfse.CancelamentoPedido, AcaoAuditoriaNfse.NotaEnviada],
            daNota.Select(a => a.Acao));
        Assert.Equal("ana", daNota[2].Usuario);
        Assert.Contains("R$ 215,96", daNota[2].Descricao);
        Assert.Contains("FULANO DE TESTE", daNota[2].Descricao);
        Assert.All(daNota, a => Assert.Equal(pedido.EmissorId, a.EmissorId));

        var doEmissor = await auditoria.BuscarAsync(new FiltroAuditoria(EmissorId: pedido.EmissorId));
        Assert.Contains(doEmissor, a => a.Acao == AcaoAuditoriaNfse.EmissorCriado && a.Emissor == "EMPRESA TESTE");
        Assert.Contains(doEmissor, a => a.Acao == AcaoAuditoriaNfse.CertificadoCarregado && a.Usuario == "teste");
        Assert.Contains(doEmissor, a => a.Acao == AcaoAuditoriaNfse.AliquotaInformada && a.Descricao.Contains("ISS 2%"));

        var emissor = (await emissores.GetTodosAsync()).Single(e => e.Id == pedido.EmissorId);
        emissor.RazaoSocial = "EMPRESA TESTE RENOMEADA";
        await emissores.SalvarAsync(emissor, "carla");
        var alterado = Assert.Single(await auditoria.BuscarAsync(new FiltroAuditoria(Usuario: "CAR")));
        Assert.Equal(AcaoAuditoriaNfse.EmissorAlterado, alterado.Acao);
        Assert.Contains("RazaoSocial: EMPRESA TESTE → EMPRESA TESTE RENOMEADA", alterado.Descricao);

        Assert.Equal(2, (await auditoria.BuscarAsync(new FiltroAuditoria(Usuario: "bia"))).Count);
    }

    [SkippableFact]
    public async Task Acessos_por_cnpj_perfil_e_validade()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (_, emissores, _) = Servicos();
        var outro = await emissores.SalvarAsync(new EmissorNfse
        {
            Cnpj = "11444777000161", RazaoSocial = "OUTRA EMPRESA TESTE", CodigoMunicipioIbge = "3548906", SerieDps = "1", ProximoNumeroDps = 1,
        });
        var colab = await CriarUsuarioAsync("colab", TipoAcesso.Colaborador);
        var contador = await CriarUsuarioAsync("contador", TipoAcesso.Externo);
        var admin = await CriarUsuarioAsync("chefe", TipoAcesso.Administrador);
        var acessos = new AcessoNfseService(_factory);

        await acessos.ConcederAsync(colab.Id, pedido.EmissorId, PerfilNfse.Emissao, null, null, "admin");
        await acessos.ConcederAsync(contador.Id, null, PerfilNfse.Consulta, DateTime.Today, "Escritório contábil", "admin");

        var pColab = await acessos.CarregarAsync(colab);
        Assert.True(pColab.Pode(pedido.EmissorId, AcaoNfse.Emitir));
        Assert.False(pColab.Pode(pedido.EmissorId, AcaoNfse.Cancelar));
        Assert.False(pColab.Pode(outro.Id, AcaoNfse.Ver));

        var pContador = await acessos.CarregarAsync(contador);
        Assert.True(pContador.Pode(outro.Id, AcaoNfse.Ver));      // "todos os CNPJs" vale para os novos também
        Assert.False(pContador.Pode(outro.Id, AcaoNfse.Emitir));
        Assert.False((await acessos.CarregarAsync(contador, DateTime.Today.AddDays(1))).PodeEmAlgum(AcaoNfse.Ver)); // venceu

        Assert.True((await acessos.CarregarAsync(admin)).Pode(outro.Id, AcaoNfse.Configurar));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            acessos.ConcederAsync(admin.Id, null, PerfilNfse.Consulta, null, null, "admin"));
        Assert.Contains("administrador", ex.Message);

        // Conceder de novo atualiza em vez de duplicar.
        await acessos.ConcederAsync(colab.Id, pedido.EmissorId, PerfilNfse.Completo, null, null, "admin");
        var lista = await acessos.ListarAsync();
        Assert.Equal(2, lista.Count);
        Assert.True((await acessos.CarregarAsync(colab)).Pode(pedido.EmissorId, AcaoNfse.Cancelar));
        Assert.All(lista, a => Assert.Equal("", a.Usuario!.SenhaHash));

        await acessos.RevogarAsync(lista.Single(a => a.UsuarioId == colab.Id).Id, "admin");
        Assert.False((await acessos.CarregarAsync(colab)).PodeEmAlgum(AcaoNfse.Ver));
        Assert.Equal(["colab", "contador"], (await acessos.GetMembrosAsync()).Select(u => u.Login)); // administrador fica de fora

        var trilha = await new AuditoriaNfseService(_factory).BuscarAsync(new FiltroAuditoria(Usuario: "admin"));
        Assert.Equal(4, trilha.Count(a => a.Acao is AcaoAuditoriaNfse.AcessoConcedido or AcaoAuditoriaNfse.AcessoRevogado));
        Assert.Contains(trilha, a => a.Descricao.Contains("contador (externo) em todos os CNPJs"));
    }

    [SkippableFact]
    public async Task Pacote_do_contador_tem_xml_pdf_eventos_e_resumo()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, _, _) = Servicos();
        var pacotes = new PacoteContadorService(_factory);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => pacotes.GerarAsync(pedido.EmissorId, DateTime.Today, "contador"));
        Assert.Contains("Nenhuma nota", ex.Message);

        var nota = await notas.EmitirAsync(pedido, "ana");
        await notas.ProcessarProximaAsync();
        await notas.EmitirAsync(pedido with { ValorServico = 100m }, "ana");
        await notas.ProcessarProximaAsync();
        await notas.CancelarAsync(nota.Id, "1", "Erro no valor da comissão informada", "ana");
        await notas.EmitirAsync(pedido with { ValorServico = 50m }, "ana"); // na fila: fica de fora

        var pacote = await pacotes.GerarAsync(pedido.EmissorId, DateTime.Today, "contador");
        Assert.Equal(2, pacote.QtdeNotas);
        Assert.Equal(0, pacote.QtdeSemXml);
        Assert.Equal($"NFSe_{CertificadoTeste.CnpjTeste}_{DateTime.Today:yyyy-MM}.zip", pacote.NomeArquivo);

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(pacote.Zip));
        var nomes = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Equal(2, nomes.Count(n => n.StartsWith("xml/")));
        Assert.Equal(2 - pacote.QtdeSemPdf, nomes.Count(n => n.StartsWith("danfse/")));
        Assert.Single(nomes, n => n.StartsWith("eventos/") && n.Contains("Cancelamento"));
        using var leitor = new StreamReader(zip.GetEntry("resumo.csv")!.Open());
        var csv = await leitor.ReadToEndAsync();
        Assert.Contains("FULANO DE TESTE;529.982.247-25;215,96", csv);
        Assert.Contains(";Cancelada;", csv);
        Assert.Contains(";Autorizada;", csv);

        var trilha = await new AuditoriaNfseService(_factory).BuscarAsync(new FiltroAuditoria(Acao: AcaoAuditoriaNfse.PacoteContadorGerado));
        Assert.Equal("contador", Assert.Single(trilha).Usuario);
    }

    // ── Fase 5: API e webhooks ────────────────────────────────────────

    /// <summary>Receptor de webhook simulado: responde com os códigos da fila e guarda o que chegou.</summary>
    private sealed class FakeReceptor : HttpMessageHandler
    {
        public Queue<HttpStatusCode> Respostas = new();
        public List<(string Corpo, string? Assinatura, string? Evento)> Recebidos = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var corpo = await req.Content!.ReadAsStringAsync(ct);
            Recebidos.Add((corpo,
                req.Headers.TryGetValues(AssinaturaWebhook.Cabecalho, out var a) ? a.First() : null,
                req.Headers.TryGetValues("X-Nfse-Evento", out var e) ? e.First() : null));
            return new(Respostas.Count > 0 ? Respostas.Dequeue() : HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }

    private ApiNfseService Api()
    {
        var (notas, emissores, cadastro) = Servicos();
        return new ApiNfseService(_factory, notas, cadastro, emissores);
    }

    private static EmitirNotaApi PedidoApi(string referencia, decimal valor = 120.50m) =>
        new(referencia, new TomadorApi("529.982.247-25", "FULANO DE TESTE"), valor, "Comissão apólice 999");

    [SkippableFact]
    public async Task Api_emite_com_chave_idempotente_e_isolada_por_cnpj()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var chaves = new ChaveApiNfseService(_factory);
        var criada = await chaves.CriarAsync(pedido.EmissorId, "Sistema X", permiteCancelar: false, "admin");
        Assert.StartsWith("nfse_", criada.Segredo);

        Assert.Null(await chaves.AutenticarAsync("Bearer nfse_" + criada.Chave.Prefixo + "_errado"));
        Assert.Null(await chaves.AutenticarAsync("qualquer"));
        var chave = await chaves.AutenticarAsync("Bearer " + criada.Segredo);
        Assert.NotNull(chave);

        var api = Api();
        var r1 = await api.EmitirAsync(chave, PedidoApi("PED-1"));
        Assert.Equal(202, r1.Status);
        var nota = Assert.IsType<NotaApi>(r1.Corpo);
        Assert.Equal("na_fila", nota.Situacao);
        Assert.Equal("PED-1", nota.Referencia);

        // Mesmo pedido de novo: devolve a mesma nota, sem duplicar.
        var r2 = await api.EmitirAsync(chave, PedidoApi("PED-1"));
        Assert.Equal(200, r2.Status);
        Assert.Equal(nota.Id, Assert.IsType<NotaApi>(r2.Corpo).Id);
        // Mesma referência com outro valor: conflito.
        Assert.Equal(409, (await api.EmitirAsync(chave, PedidoApi("PED-1", 99m))).Status);

        // Dado inválido: recusa (422) e registra; corrigido, a mesma referência é aceita.
        var ruim = await api.EmitirAsync(chave, PedidoApi("PED-2") with { Tomador = new TomadorApi("123", "X") });
        Assert.Equal(422, ruim.Status);
        Assert.Equal(202, (await api.EmitirAsync(chave, PedidoApi("PED-2"))).Status);

        var (notas, _, _) = Servicos();
        while (await notas.ProcessarProximaAsync()) { }
        var consulta = Assert.IsType<NotaApi>((await api.ConsultarAsync(chave, nota.Id)).Corpo);
        Assert.Equal("autorizada", consulta.Situacao);
        Assert.NotNull(consulta.ChaveAcesso);

        var pagina = Assert.IsType<PaginaApi<NotaApi>>((await api.ListarAsync(chave, "PED-2", null, null, 1, 50)).Corpo);
        Assert.Equal("PED-2", Assert.Single(pagina.Itens).Referencia);

        // Sem permissão de cancelar.
        Assert.Equal(403, (await api.CancelarAsync(chave, nota.Id, new CancelarNotaApi("1", "Erro no valor da comissão"))).Status);

        // Outra empresa não enxerga a nota.
        var (_, emissores, _) = Servicos();
        var outro = await emissores.SalvarAsync(new EmissorNfse { Cnpj = "11444777000161", RazaoSocial = "OUTRA", CodigoMunicipioIbge = "3548906", SerieDps = "1", ProximoNumeroDps = 1 });
        var chaveOutra = await chaves.AutenticarAsync((await chaves.CriarAsync(outro.Id, "Outro", false, "admin")).Segredo);
        Assert.Equal(404, (await api.ConsultarAsync(chaveOutra!, nota.Id)).Status);

        var conferencia = await api.ConferirAsync(pedido.EmissorId, null, null);
        Assert.Equal(2, conferencia.Count);
        Assert.All(conferencia, l => Assert.Equal(StatusNota.Autorizada, l.StatusNota));

        await chaves.RevogarAsync(criada.Chave.Id, "admin");
        Assert.Null(await chaves.AutenticarAsync(criada.Segredo));
    }

    [SkippableFact]
    public async Task Webhook_assinado_com_retentativa_e_cancelamento()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var opts = new NfseOptions { ChaveMestra = ChaveFixa };
        var receptor = new FakeReceptor();
        receptor.Respostas.Enqueue(HttpStatusCode.InternalServerError);
        var webhooks = new WebhookNfseService(_factory, new ProtetorSegredos(opts), new WebhookEnviador(receptor));

        Assert.Throws<InvalidOperationException>(() => WebhookNfseService.ValidarUrl("http://exemplo.com.br/hook"));
        var salvo = await webhooks.SalvarAsync(new WebhookNfse { Nome = "Sistema X", Url = "http://localhost/hook" }, "admin");
        Assert.StartsWith("whsec_", salvo.SegredoNovo);

        var chaves = new ChaveApiNfseService(_factory);
        var chave = await chaves.AutenticarAsync((await chaves.CriarAsync(pedido.EmissorId, "Sistema X", true, "admin")).Segredo);
        var api = Api();
        var nota = Assert.IsType<NotaApi>((await api.EmitirAsync(chave!, PedidoApi("PED-9"))).Corpo);
        var (notas, _, _) = Servicos();
        while (await notas.ProcessarProximaAsync()) { }

        // 1ª tentativa: o receptor responde 500 → reagenda.
        Assert.True(await webhooks.ProcessarProximaAsync());
        var e1 = Assert.Single(await webhooks.GetEntregasAsync(null, null));
        Assert.Equal(StatusEntregaWebhook.Pendente, e1.Status);
        Assert.Equal(500, e1.UltimoStatusHttp);
        Assert.NotNull(e1.ProximaTentativaEm);
        Assert.False(await webhooks.ProcessarProximaAsync()); // ainda não é hora

        await using (var ctx = _factory.CreateDbContext())
            await ctx.EntregasWebhookNfse.ExecuteUpdateAsync(s => s.SetProperty(e => e.ProximaTentativaEm, DateTime.Now.AddMinutes(-1)));
        Assert.True(await webhooks.ProcessarProximaAsync());
        Assert.Equal(StatusEntregaWebhook.Entregue, Assert.Single(await webhooks.GetEntregasAsync(null, null)).Status);

        var (corpo, assinatura, evento) = receptor.Recebidos[^1];
        Assert.Equal(WebhooksNfse.Autorizada, evento);
        Assert.True(AssinaturaWebhook.Verificar(salvo.SegredoNovo!, corpo, assinatura, DateTimeOffset.Now));
        Assert.False(AssinaturaWebhook.Verificar(salvo.SegredoNovo!, corpo.Replace("120.5", "999"), assinatura, DateTimeOffset.Now));
        var recebido = System.Text.Json.JsonSerializer.Deserialize<EventoWebhookApi>(corpo, JsonApi.Opcoes)!;
        Assert.Equal("PED-9", recebido.Nota!.Referencia);
        Assert.Equal("autorizada", recebido.Nota.Situacao);
        Assert.Equal(receptor.Recebidos[0].Corpo, corpo); // a retentativa manda o mesmo evento (mesmo id)

        // Cancelar pela API gera o aviso "nota.cancelada".
        var cancelada = await api.CancelarAsync(chave!, nota.Id, new CancelarNotaApi("1", "Erro no valor da comissão informada"));
        Assert.Equal(200, cancelada.Status);
        Assert.True(await webhooks.ProcessarProximaAsync());
        Assert.Equal(WebhooksNfse.Cancelada, receptor.Recebidos[^1].Evento);

        var linha = Assert.Single(await api.ConferirAsync(pedido.EmissorId, null, null));
        Assert.Equal(StatusEntregaWebhook.Entregue, linha.Aviso);
        Assert.Equal(2, linha.Avisos);
    }

    [SkippableFact]
    public async Task Api_http_autentica_emite_e_publica_openapi()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var segredo = (await new ChaveApiNfseService(_factory).CriarAsync(pedido.EmissorId, "Sistema X", false, "admin")).Segredo;

        await using var fabrica = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("ConnectionStrings:Default", _conn)
            .UseSetting("Nfse:ChaveMestra", ChaveFixa)
            .UseSetting("Nfse:ProcessarFila", "false"));
        var http = fabrica.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/v1/emissor")).StatusCode);

        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", segredo);
        var emissor = await http.GetStringAsync("/v1/emissor");
        Assert.Contains(CertificadoTeste.CnpjTeste, emissor);
        Assert.Contains("\"servicos\"", emissor);

        var corpo = """{"referencia":"HTTP-1","tomador":{"documento":"52998224725","nome":"FULANO DE TESTE"},"valor":80.10,"descricao":"Comissão"}""";
        var resp = await http.PostAsync("/v1/notas", new StringContent(corpo, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
        var nota = System.Text.Json.JsonSerializer.Deserialize<NotaApi>(await resp.Content.ReadAsStringAsync(), JsonApi.Opcoes)!;
        Assert.Equal("na_fila", nota.Situacao);

        var de_novo = await http.PostAsync("/v1/notas", new StringContent(corpo, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, de_novo.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/v1/notas/{nota.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1/notas/999999")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.GetAsync($"/v1/notas/{nota.Id}/danfse")).StatusCode);

        var openapi = await http.GetStringAsync("/openapi/v1.json");
        Assert.Contains("/v1/notas/{id}/cancelamento", openapi);
        Assert.Contains("bearer", openapi);
    }

    // ── Fase 6: recebimento e conciliação ─────────────────────────────

    [SkippableFact]
    public async Task Recebimento_manual_pendencias_e_conciliacao_ofx()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, _, cadastro) = Servicos();
        var ciclano = await cadastro.SalvarTomadorAsync(new Tomador { Documento = "11444777000161", Nome = "SEGURADORA MODELO S.A." });

        // a: valor único → casa sozinho. b e c: mesmo valor, o nome no extrato decide. d: sem crédito. e: marcada à mão.
        var a = await notas.EmitirAsync(pedido with { ValorServico = 310.40m }, "teste");
        var b = await notas.EmitirAsync(pedido with { ValorServico = 100m }, "teste");
        var c = await notas.EmitirAsync(pedido with { ValorServico = 100m, TomadorId = ciclano.Id }, "teste");
        var d = await notas.EmitirAsync(pedido with { ValorServico = 55m }, "teste");
        var e = await notas.EmitirAsync(pedido with { ValorServico = 77m }, "teste");
        while (await notas.ProcessarProximaAsync()) { }

        var rec = new RecebimentoNfseService(_factory);
        Assert.Equal(5, (await rec.PendenciasAsync(new FiltroPendencias(pedido.EmissorId))).Count);
        await rec.MarcarRecebidaAsync(e.Id, DateTime.Today, 77m, "PIX conferido no app do banco", "teste");
        await Assert.ThrowsAsync<InvalidOperationException>(() => rec.MarcarRecebidaAsync(e.Id, DateTime.Today, 77m, null, "teste"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rec.MarcarRecebidaAsync(d.Id, DateTime.Today.AddDays(1), 55m, null, "teste"));

        var hoje = DateTime.Today.ToString("yyyyMMdd");
        var ofx = OfxTests.Sgml(
            ("T1", hoje, "310.40", "TED RECEBIDA FULANO"),
            ("T2", hoje, "100.00", "TED SEGURADORA MODELO"),
            ("T3", hoje, "100.00", "PIX RECEBIDO 52998224725"),
            ("T4", hoje, "999.99", "TRANSF ENTRE CONTAS"),
            ("T5", hoje, "-20.00", "TARIFA"));
        var r = await rec.ImportarOfxAsync(pedido.EmissorId, "extrato.ofx", ofx, "teste");
        Assert.Equal(5, r.Lidos);
        Assert.Equal(1, r.Debitos);
        Assert.Equal(4, r.Novos);
        Assert.Equal(3, r.Conciliados);
        Assert.Equal(1, r.Pendentes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rec.ImportarOfxAsync(pedido.EmissorId, "extrato.ofx", ofx, "teste"));

        await using (var ctx = _factory.CreateDbContext())
        {
            var lanc = await ctx.LancamentosBancarios.ToDictionaryAsync(l => l.FitId);
            Assert.Equal(a.Id, lanc["T1"].NotaId);
            Assert.Equal(c.Id, lanc["T2"].NotaId);   // nome "MODELO" na descrição
            Assert.Equal(b.Id, lanc["T3"].NotaId);   // CPF na descrição
            Assert.Equal(SituacaoLancamento.Pendente, lanc["T4"].Situacao);
            Assert.Equal(RecebimentoNfseService.OrigemOfx, (await ctx.NotasFiscaisServico.FindAsync(a.Id))!.RecebimentoOrigem);
        }

        // Extrato sobreposto (outro arquivo com T1 de novo + um crédito novo): não duplica.
        var ofx2 = OfxTests.Sgml(("T1", hoje, "310.40", "TED RECEBIDA FULANO"), ("T6", hoje, "54.00", "PIX FULANO"));
        var r2 = await rec.ImportarOfxAsync(pedido.EmissorId, "extrato2.ofx", ofx2, "teste");
        Assert.Equal(1, r2.Novos);
        Assert.Equal(1, r2.JaImportados);
        Assert.Equal(0, r2.Conciliados);

        // Valor diferente: aparece como sugestão e o usuário vincula.
        long t6;
        await using (var ctx = _factory.CreateDbContext()) t6 = (await ctx.LancamentosBancarios.FirstAsync(l => l.FitId == "T6")).Id;
        var sugestoes = await rec.SugestoesAsync(t6);
        Assert.Equal(d.Id, sugestoes[0].Nota.Id);
        await rec.VincularAsync(t6, d.Id, "teste");
        Assert.Empty(await rec.PendenciasAsync(new FiltroPendencias(pedido.EmissorId)));

        // Desfazer solta o lançamento.
        await rec.DesfazerAsync(d.Id, "teste");
        var pend = Assert.Single(await rec.PendenciasAsync(new FiltroPendencias(pedido.EmissorId)));
        Assert.Equal(d.Id, pend.NotaId);
        Assert.Equal(2, (await rec.GetLancamentosAsync(pedido.EmissorId, SituacaoLancamento.Pendente, null, null)).Count);
        Assert.Equal(1, RecebimentoNfseService.Resumir([pend]).PorFaixa[0].Quantidade);
    }

    [SkippableFact]
    public async Task Assistente_consulta_prepara_rascunho_e_so_emite_com_clique()
    {
        Skip.If(_baseConn is null, "Defina NFSE_TEST_PG para rodar.");
        var pedido = await PrepararAsync();
        var (notas, emissores, cadastro) = Servicos();
        await notas.EmitirAsync(pedido with { ValorServico = 300m }, "teste");
        while (await notas.ProcessarProximaAsync()) { }
        var mes = DateTime.Today.ToString("yyyy-MM");

        var roteiro = new ClienteAssistenteRoteiro(
            ClienteAssistenteRoteiro.Ferramenta("t1", "listar_cnpjs", new { }),
            ClienteAssistenteRoteiro.Ferramenta("t2", "buscar_tomadores", new { texto = "fulano" }),
            ClienteAssistenteRoteiro.Ferramenta("t3", "preparar_nota", new
            {
                emissor_id = pedido.EmissorId, servico_id = pedido.ServicoId, tomador_id = pedido.TomadorId,
                valor_servico = 300, competencia = mes, descricao = "Comissão apólice 999",
            }),
            ClienteAssistenteRoteiro.Texto("Preparei o rascunho 1. Revise e clique em Emitir."));
        var ferramentas = new FerramentasAssistenteNfse(_factory, emissores, cadastro, new ConsultaNfseService(_factory), new RecebimentoNfseService(_factory));
        var servico = new AssistenteNfseService(roteiro, ferramentas, notas, new NfseOptions());
        var conversa = servico.NovaConversa(PermissoesNfse.Administrador, "teste");

        var resposta = await conversa.EnviarAsync("emite uma nota de 300 reais para o Fulano, comissão apólice 999");
        Assert.Equal("Preparei o rascunho 1. Revise e clique em Emitir.", resposta.Texto);
        Assert.Equal(["CNPJs e serviços", "tomadores", "rascunho de nota"], resposta.Consultas);
        var rascunho = Assert.Single(resposta.NovosRascunhos);
        Assert.Equal(6m, rascunho.ValorIss);                     // 2% de 300
        Assert.Contains(rascunho.Avisos, a => a.Contains("mesmo valor"));   // já existe nota igual no mês
        Assert.Equal(4, roteiro.Recebidos.Count);

        // O histórico reenviado tem a pergunta, cada resposta do modelo como veio e os resultados das ferramentas.
        var mensagens = roteiro.Recebidos[^1]["messages"]!.AsArray();
        Assert.Equal("system", mensagens[0]!["role"]!.GetValue<string>());
        Assert.Equal(8, mensagens.Count);   // system, user, 3 × (assistant + tool)
        Assert.Equal("pensando em t3", mensagens[^2]!["reasoning"]!.GetValue<string>());
        var resultado = mensagens[^1]!;
        Assert.Equal("tool", resultado["role"]!.GetValue<string>());
        Assert.Equal("t3", resultado["tool_call_id"]!.GetValue<string>());
        Assert.Contains("\"emitida\":false", resultado["content"]!.GetValue<string>());
        Assert.Contains("FULANO DE TESTE", mensagens[5]!["content"]!.GetValue<string>());
        Assert.Equal(5, roteiro.Recebidos[0]["tools"]!.AsArray().Count);

        // Nada foi emitido até o clique.
        await using (var ctx = _factory.CreateDbContext())
            Assert.Equal(1, await ctx.NotasFiscaisServico.CountAsync(n => n.ValorServico == 300m));
        var nota = await servico.EmitirRascunhoAsync(conversa, rascunho);
        Assert.Equal(StatusNota.NaFila, nota.Status);
        Assert.Equal("Comissão apólice 999", nota.Descricao);

        // Sem permissão de emitir: a ferramenta devolve erro ao modelo e não cria rascunho.
        var soVer = PermissoesNfse.De([new AcessoNfse { UsuarioId = 1, EmissorId = pedido.EmissorId, Perfil = PerfilNfse.Consulta }], DateTime.Today);
        var roteiro2 = new ClienteAssistenteRoteiro(
            ClienteAssistenteRoteiro.Ferramenta("u1", "preparar_nota", new
            {
                emissor_id = pedido.EmissorId, servico_id = pedido.ServicoId, tomador_id = pedido.TomadorId,
                valor_servico = 10, competencia = mes, descricao = "Comissão teste",
            }),
            ClienteAssistenteRoteiro.Texto("Você não tem permissão para emitir por este CNPJ."));
        var conversa2 = new AssistenteNfseService(roteiro2, ferramentas, notas, new NfseOptions()).NovaConversa(soVer, "consulta");
        var r2 = await conversa2.EnviarAsync("emite 10 reais pro fulano");
        Assert.Empty(r2.NovosRascunhos);
        Assert.StartsWith("Erro: Você não tem permissão para emitir", roteiro2.Recebidos[^1]["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => servico.EmitirRascunhoAsync(conversa2, rascunho));

        // Falha no meio (roteiro acaba): o histórico volta ao ponto de antes da pergunta.
        var antes = conversa2.TamanhoHistorico;
        await Assert.ThrowsAsync<InvalidOperationException>(() => conversa2.EnviarAsync("e agora?"));
        Assert.Equal(antes, conversa2.TamanhoHistorico);
    }
}
