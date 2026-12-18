using System.Net;
using System.Text;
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
}
