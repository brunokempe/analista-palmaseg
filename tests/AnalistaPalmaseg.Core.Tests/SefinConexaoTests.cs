using System.Net;
using System.Security.Authentication;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class SefinConexaoTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public Uri? Url { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri;
            return Task.FromResult(responder(request));
        }
    }

    private static readonly string IdTeste =
        DpsXmlBuilder.MontarIdDps("3550308", CertificadoTeste.CnpjTeste, "1", NotaFiscalService.NumeroDpsTeste);

    private static async Task<(TesteConexaoSefin R, Uri? Url)> Testar(Func<HttpRequestMessage, HttpResponseMessage> responder,
        AmbienteNfse ambiente = AmbienteNfse.Homologacao)
    {
        var h = new Handler(responder);
        using var cert = CertificadoDigital.Carregar(CertificadoTeste.GerarPfx(), CertificadoTeste.Senha);
        var r = await new SefinClient(_ => h).TestarConexaoAsync(IdTeste, ambiente, cert);
        return (r, h.Url);
    }

    [Fact]
    public async Task Dps_inexistente_quer_dizer_conexao_ok_na_producao_restrita()
    {
        var (r, url) = await Testar(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.True(r.Ok);
        Assert.Equal(404, r.StatusHttp);
        Assert.Equal("sefin.producaorestrita.nfse.gov.br", url!.Host);
        // Na URL vão só os 42 números (a Sefin responde E2400 se for com o prefixo "DPS").
        Assert.EndsWith("/SefinNacional/dps/" + IdTeste[3..], url.AbsolutePath);
        Assert.Equal(45, IdTeste.Length);
        Assert.Matches("^[0-9]{42}$", url.Segments[^1]);
    }

    [Fact]
    public async Task Producao_usa_o_host_de_producao()
    {
        var (_, url) = await Testar(_ => new HttpResponseMessage(HttpStatusCode.NotFound), AmbienteNfse.Producao);
        Assert.Equal("sefin.nfse.gov.br", url!.Host);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false, "recusou o certificado")]
    [InlineData(HttpStatusCode.ServiceUnavailable, false, "indisponível")]
    [InlineData(HttpStatusCode.BadRequest, true, "inesperada")]
    public async Task Respostas_da_sefin(HttpStatusCode status, bool ok, string trecho)
    {
        var (r, _) = await Testar(_ => new HttpResponseMessage(status) { Content = new StringContent("{\"erro\":\"x\"}") });
        Assert.Equal(ok, r.Ok);
        Assert.Contains(trecho, r.Titulo);
    }

    [Fact]
    public async Task Falha_de_tls_aponta_para_o_certificado()
    {
        var (r, _) = await Testar(_ => throw new HttpRequestException("SSL", new AuthenticationException("handshake falhou")));
        Assert.False(r.Ok);
        Assert.Contains("TLS", r.Titulo);
        Assert.Contains("handshake falhou", r.Detalhe);
    }

    [Fact]
    public async Task Sem_rede_diz_que_nao_chegou_ao_servidor()
    {
        var (r, _) = await Testar(_ => throw new HttpRequestException("Nome não resolvido"));
        Assert.False(r.Ok);
        Assert.Equal("Sem conexão com a Sefin", r.Titulo);
    }
}
