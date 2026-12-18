using System.Text;
using System.Xml;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class DanfseTests
{
    /// <summary>NFS-e autorizada montada em volta de uma DPS do gestor (mesma estrutura devolvida pela Sefin).</summary>
    private static string XmlNfse(bool homologacao = true)
    {
        var nota = DpsTests.NotaExemplo(issRetido: true);
        nota.Ambiente = homologacao ? AmbienteNfse.Homologacao : AmbienteNfse.Producao;
        nota.Servico!.CodigoTributacaoNacional = "100102";
        nota.Servico.CodigoNbs = "109061100";
        var dps = DpsXmlBuilder.MontarDps(nota, "Gestor-1.0", new DateTimeOffset(2026, 12, 18, 18, 7, 26, TimeSpan.FromHours(-3)));
        var chave = "3548906" + "2" + new string('1', 41) + "7";
        return $"""
            <NFSe xmlns="{DpsXmlBuilder.Namespace}" versao="1.02"><infNFSe Id="NFS{chave[..50]}">
            <xLocEmi>São Carlos</xLocEmi><xLocPrestacao>São Carlos</xLocPrestacao><nNFSe>1</nNFSe>
            <cLocIncid>3548906</cLocIncid><xLocIncid>São Carlos</xLocIncid>
            <xTribNac>Agenciamento, corretagem ou intermediação de seguros.</xTribNac>
            <verAplic>SefinNacional_1.8.0</verAplic><ambGer>2</ambGer><tpEmis>1</tpEmis><procEmi>1</procEmi><cStat>100</cStat>
            <dhProc>2026-12-18T18:08:15-03:00</dhProc><nDFSe>1084</nDFSe>
            <emit><CNPJ>{CertificadoTeste.CnpjTeste}</CNPJ><xNome>EMPRESA TESTE</xNome>
            <enderNac><xLgr>RUA A</xLgr><nro>11</nro><xBairro>CENTRO</xBairro><cMun>3548906</cMun><UF>SP</UF><CEP>13560000</CEP></enderNac></emit>
            <valores><vBC>215.96</vBC><pAliqAplic>2.00</pAliqAplic><vISSQN>4.32</vISSQN><vTotalRet>4.32</vTotalRet><vLiq>211.64</vLiq></valores>
            {dps.DocumentElement!.OuterXml}</infNFSe></NFSe>
            """;
    }

    [Theory]
    [InlineData(StatusNota.Autorizada)]
    [InlineData(StatusNota.Cancelada)]
    [InlineData(StatusNota.Substituida)]
    public void Gera_pdf_de_uma_pagina(StatusNota status)
    {
        var pdf = GeradorDanfse.Gerar(XmlNfse(), status);
        var texto = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF", texto);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(texto, @"/Type\s*/Page[^s]").Count);
    }

    [Fact]
    public void Xml_que_nao_e_nfse_e_recusado() =>
        Assert.Throws<InvalidOperationException>(() => GeradorDanfse.Gerar("<DPS/>"));

    [Fact]
    public void Uf_pelo_codigo_ibge()
    {
        Assert.Equal("SP", GeradorDanfse.Uf("3549102"));
        Assert.Equal("DF", GeradorDanfse.Uf("5300108"));
        Assert.Null(GeradorDanfse.Uf("99"));
    }

    [Fact]
    public void Grava_exemplo_para_conferencia_visual()
    {
        var destino = Environment.GetEnvironmentVariable("DANFSE_EXEMPLO");
        if (string.IsNullOrEmpty(destino)) return;
        var xml = File.Exists(destino + ".xml") ? File.ReadAllText(destino + ".xml") : XmlNfse();
        File.WriteAllBytes(destino, GeradorDanfse.Gerar(xml, StatusNota.Autorizada, c => c == "3550308" ? "São Paulo" : null));
    }
}
