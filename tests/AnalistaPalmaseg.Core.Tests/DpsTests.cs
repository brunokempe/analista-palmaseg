using System.Net;
using System.Text;
using System.Xml;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class DpsTests
{
    public static NotaFiscalServico NotaExemplo(bool issRetido = false) => new()
    {
        Emissor = new EmissorNfse
        {
            Cnpj = CertificadoTeste.CnpjTeste, RazaoSocial = "EMPRESA TESTE", CodigoMunicipioIbge = "3548906",
            OpcaoSimplesNacional = OpcaoSimplesNacional.MeEpp, Ambiente = AmbienteNfse.Homologacao,
        },
        Servico = new ServicoNfse { Nome = "Corretagem", CodigoTributacaoNacional = "100101" },
        Tomador = new Tomador
        {
            TipoPessoa = TipoPessoa.Fisica, Documento = "52998224725", Nome = "FULANO DE TESTE",
            Cep = "13560000", CodigoMunicipioIbge = "3548906", Logradouro = "Rua A", Numero = "10", Bairro = "Centro",
        },
        SerieDps = "1", NumeroDps = 546, Ambiente = AmbienteNfse.Homologacao,
        Competencia = new DateTime(2026, 12, 1), ValorServico = 215.96m, AliquotaTributos = 1m,
        AliquotaIss = 2m, IssRetido = issRetido, Descricao = "Comissão apólice 15266014 / 0",
    };

    private static readonly DateTimeOffset Emissao = new(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(-3));

    [Fact]
    public void Id_da_dps_tem_45_caracteres()
    {
        var id = DpsXmlBuilder.MontarIdDps("3548906", CertificadoTeste.CnpjTeste, "1", 546);
        Assert.Equal(45, id.Length);
        Assert.Equal("DPS" + "3548906" + "2" + "11222333000181" + "00001" + "000000000000546", id);
    }

    [Fact]
    public void Dps_tem_campos_e_ordem_do_leiaute()
    {
        var doc = DpsXmlBuilder.MontarDps(NotaExemplo(), "Gestor-1.0", Emissao);
        var inf = (XmlElement)doc.DocumentElement!.FirstChild!;
        var ordem = inf.ChildNodes.OfType<XmlElement>().Select(e => e.LocalName).ToArray();
        Assert.Equal(["tpAmb", "dhEmi", "verAplic", "serie", "nDPS", "dCompet", "tpEmit", "finNFSe", "cLocEmi", "prest", "toma",
            "indDest", "serv", "valores"], ordem);
        Assert.Equal("1.02", doc.DocumentElement!.GetAttribute("versao"));
        Assert.Equal("2026-12-18T10:00:00-03:00", inf["dhEmi"]!.InnerText);
        Assert.Equal("215.96", inf["valores"]!["vServPrest"]!["vServ"]!.InnerText);
        Assert.Equal("1.00", inf["valores"]!["trib"]!["totTrib"]!["pTotTribSN"]!.InnerText);
        Assert.Equal("52998224725", inf["toma"]!["CPF"]!.InnerText);
        Assert.NotNull(inf["toma"]!["end"]);
        Assert.Null(inf["valores"]!["trib"]!["tribMun"]!["pAliq"]);
    }

    [Fact]
    public void Iss_retido_informa_tipo_e_aliquota()
    {
        var doc = DpsXmlBuilder.MontarDps(NotaExemplo(issRetido: true), "Gestor-1.0", Emissao);
        var tribMun = doc.GetElementsByTagName("tribMun")[0]!;
        Assert.Equal("2", tribMun["tpRetISSQN"]!.InnerText);
        Assert.Equal("2.00", tribMun["pAliq"]!.InnerText);
    }

    [Fact]
    public void Substituicao_motivo_99_exige_descricao()
    {
        var subst = new DpsXmlBuilder.DadosSubstituicao(new string('1', 50), "99", null);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DpsXmlBuilder.MontarDps(NotaExemplo(), "Gestor-1.0", Emissao, subst));
        Assert.Contains("99", ex.Message);

        var ok = DpsXmlBuilder.MontarDps(NotaExemplo(), "Gestor-1.0", Emissao,
            subst with { Motivo = "Valor da comissão estava errado" });
        Assert.NotNull(ok.GetElementsByTagName("xMotivo")[0]);
    }

    [Fact]
    public void Assinatura_envelopada_confere()
    {
        using var cert = CertificadoDigital.Carregar(CertificadoTeste.GerarPfx(), CertificadoTeste.Senha, somenteLeitura: true);
        var doc = DpsXmlBuilder.MontarDps(NotaExemplo(), "Gestor-1.0", Emissao);
        AssinaturaXml.Assinar(doc, cert);
        var texto = AssinaturaXml.ParaTexto(doc);

        var lido = new XmlDocument { PreserveWhitespace = true };
        lido.LoadXml(texto);
        Assert.True(AssinaturaXml.Verificar(lido));
        Assert.Contains("rsa-sha256", texto);

        lido.GetElementsByTagName("vServ")[0]!.InnerText = "999.99";
        Assert.False(AssinaturaXml.Verificar(lido));
    }

    [Fact]
    public void Pedido_de_cancelamento()
    {
        var chave = new string('3', 50);
        var doc = DpsXmlBuilder.MontarPedidoCancelamento(chave, AmbienteNfse.Homologacao, CertificadoTeste.CnpjTeste,
            1, "1", "Erro no valor da comissão informada", "Gestor-1.0", Emissao);
        var inf = (XmlElement)doc.DocumentElement!.FirstChild!;
        Assert.Equal($"PRE{chave}101101", inf.GetAttribute("Id"));
        Assert.Equal($"PRE{chave}101101001",
            DpsXmlBuilder.MontarIdEvento(chave, TipoEventoNfse.Cancelamento, 1, AmbienteNfse.Producao));
        Assert.Throws<InvalidOperationException>(() => DpsXmlBuilder.MontarPedidoCancelamento(chave,
            AmbienteNfse.Homologacao, CertificadoTeste.CnpjTeste, 1, "1", "curto", "Gestor-1.0", Emissao));
    }

    [Fact]
    public void Iss_retido_sem_endereco_do_tomador_e_barrado_antes_de_enviar()
    {
        var nota = NotaExemplo(issRetido: true);
        nota.Tomador!.Logradouro = null;
        nota.Tomador.Bairro = " ";
        var ex = Assert.Throws<InvalidOperationException>(() => DpsXmlBuilder.MontarDps(nota, "Gestor-1.0", Emissao));
        Assert.Contains("E0237", ex.Message);
        Assert.Contains("logradouro, bairro", ex.Message);

        var semRetencao = NotaExemplo(issRetido: false);
        semRetencao.Tomador!.Logradouro = null;
        DpsXmlBuilder.MontarDps(semRetencao, "Gestor-1.0", Emissao); // sem retenção o endereço é opcional
    }

    [Fact]
    public void Producao_segue_no_leiaute_1_01_sem_campos_novos()
    {
        var nota = NotaExemplo();
        nota.Ambiente = AmbienteNfse.Producao;
        var doc = DpsXmlBuilder.MontarDps(nota, "Gestor-1.0", Emissao);
        Assert.Equal("1.01", doc.DocumentElement!.GetAttribute("versao"));
        Assert.Empty(doc.GetElementsByTagName("finNFSe"));
        Assert.Empty(doc.GetElementsByTagName("indDest"));
    }

    [Theory]
    [InlineData(false, TipoPessoa.Fisica)]
    [InlineData(true, TipoPessoa.Fisica)]
    [InlineData(false, TipoPessoa.Juridica)]
    public void Dps_de_homologacao_assinada_passa_no_xsd_oficial(bool issRetido, TipoPessoa tipo)
    {
        var nota = NotaExemplo(issRetido);
        nota.Servico!.CodigoTributacaoNacional = "100102";
        nota.Servico.CodigoNbs = "109061100";
        if (tipo == TipoPessoa.Juridica)
        {
            nota.Tomador!.TipoPessoa = TipoPessoa.Juridica;
            nota.Tomador.Documento = "61198164000160";
            nota.Tomador.Complemento = "Rua Guaianases, 1238";
        }
        using var cert = CertificadoDigital.Carregar(CertificadoTeste.GerarPfx(), CertificadoTeste.Senha, somenteLeitura: true);
        var doc = DpsXmlBuilder.MontarDps(nota, "Gestor-1.0", Emissao);
        AssinaturaXml.Assinar(doc, cert);

        var erros = new ValidadorSchemaNfse(new NfseOptions()).Validar(doc);
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Schemas", "Nfse", "1.02", "DPS_v1.02.xsd")));
        Assert.True(erros.Count == 0, string.Join(Environment.NewLine, erros));
    }

    [Fact]
    public void Pedido_de_cancelamento_de_homologacao_passa_no_xsd_oficial()
    {
        using var cert = CertificadoDigital.Carregar(CertificadoTeste.GerarPfx(), CertificadoTeste.Senha, somenteLeitura: true);
        var doc = DpsXmlBuilder.MontarPedidoCancelamento(new string('3', 50), AmbienteNfse.Homologacao, CertificadoTeste.CnpjTeste,
            1, "1", "Erro no valor da comissão informada", "Gestor-1.0", Emissao);
        AssinaturaXml.Assinar(doc, cert);
        var erros = new ValidadorSchemaNfse(new NfseOptions()).Validar(doc);
        Assert.True(erros.Count == 0, string.Join(Environment.NewLine, erros));
    }

    [Fact]
    public void Gzip_ida_e_volta() =>
        Assert.Equal("<a>ç</a>", AssinaturaXml.DeGzipBase64(AssinaturaXml.GzipBase64("<a>ç</a>")));
}

public class SefinClientTests
{
    private sealed class FakeHandler(HttpStatusCode status, string corpo) : HttpMessageHandler
    {
        public HttpRequestMessage? Ultima;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Ultima = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(corpo, Encoding.UTF8, "application/json") });
        }
    }

    private static readonly System.Security.Cryptography.X509Certificates.X509Certificate2 Cert =
        CertificadoDigital.Carregar(CertificadoTeste.GerarPfx(), CertificadoTeste.Senha, somenteLeitura: true);

    [Fact]
    public async Task Emissao_aceita()
    {
        var xml = $"<NFSe xmlns=\"{DpsXmlBuilder.Namespace}\"><infNFSe><nNFSe>549</nNFSe><dhProc>2026-12-09T09:47:00-03:00</dhProc></infNFSe></NFSe>";
        var corpo = $$"""{"chaveAcesso":"{{new string('3', 50)}}","nfseXmlGZipB64":"{{AssinaturaXml.GzipBase64(xml)}}"}""";
        var fake = new FakeHandler(HttpStatusCode.Created, corpo);
        var r = await new SefinClient(_ => fake).EmitirAsync("<DPS/>", AmbienteNfse.Homologacao, Cert);

        Assert.Equal(ResultadoSefin.Sucesso, r.Resultado);
        Assert.Equal(new string('3', 50), r.ChaveAcesso);
        Assert.Equal("549", SefinClient.LerDadosNfse(r.XmlNfse!).Numero);
        Assert.Equal("sefin.producaorestrita.nfse.gov.br", fake.Ultima!.RequestUri!.Host);
        Assert.EndsWith("/SefinNacional/nfse", fake.Ultima.RequestUri.AbsolutePath);
    }

    [Fact]
    public async Task Rejeicao_traz_codigo()
    {
        var corpo = """{"erros":[{"codigo":"E0078","descricao":"Quando o campo cMotivo = 99, o campo xMotivo deve ser informado obrigatoriamente."}]}""";
        var r = await new SefinClient(_ => new FakeHandler(HttpStatusCode.BadRequest, corpo))
            .EmitirAsync("<DPS/>", AmbienteNfse.Homologacao, Cert);
        Assert.Equal(ResultadoSefin.Rejeitado, r.Resultado);
        Assert.Equal("E0078", r.Erros![0].Codigo);
    }

    [Fact]
    public async Task Erro_503_e_transitorio()
    {
        var r = await new SefinClient(_ => new FakeHandler(HttpStatusCode.ServiceUnavailable, "fora"))
            .EmitirAsync("<DPS/>", AmbienteNfse.Producao, Cert);
        Assert.Equal(ResultadoSefin.Transitorio, r.Resultado);
    }
}
