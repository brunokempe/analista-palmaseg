using System.Text;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class OfxTests
{
    /// <summary>OFX 1.x em SGML, Windows-1252, como o exportado pela maioria dos bancos.</summary>
    internal static byte[] Sgml(params (string FitId, string Data, string Valor, string Memo)[] lancamentos)
    {
        var sb = new StringBuilder("""
            OFXHEADER:100
            DATA:OFXSGML
            VERSION:102
            ENCODING:USASCII
            CHARSET:1252

            <OFX>
            <BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>BRL
            <BANKACCTFROM><BANKID>0341<ACCTID>12345-6<ACCTTYPE>CHECKING</BANKACCTFROM>
            <BANKTRANLIST><DTSTART>20261201000000[-3:BRT]<DTEND>20261217000000[-3:BRT]

            """);
        foreach (var (fit, data, valor, memo) in lancamentos)
            sb.Append($"<STMTTRN>\n<TRNTYPE>{(valor.StartsWith('-') ? "DEBIT" : "CREDIT")}\n<DTPOSTED>{data}120000[-3:BRT]\n<TRNAMT>{valor}\n<FITID>{fit}\n<MEMO>{memo}\n</STMTTRN>\n");
        sb.Append("</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Fact]
    public void Le_sgml_1252_com_virgula_e_acentos()
    {
        var ofx = LeitorOfx.Ler(Sgml(("1", "20261210", "1.290,40", "TED RECEBIDA PORTO SEGURO CIA"), ("2", "20261211", "-50.00", "TARIFA"),
            ("3", "20261212", "215,96", "PIX RECEBIDO JOSÉ")));
        Assert.Equal("0341", ofx.Banco);
        Assert.Equal("12345-6", ofx.Conta);
        Assert.Equal(new DateTime(2026, 12, 1), ofx.De);
        Assert.Equal(3, ofx.Transacoes.Count);
        Assert.Equal(1290.40m, ofx.Transacoes[0].Valor);
        Assert.Equal(-50m, ofx.Transacoes[1].Valor);
        Assert.Equal(new DateTime(2026, 12, 12), ofx.Transacoes[2].Data);
        Assert.Equal("PIX RECEBIDO JOSÉ", ofx.Transacoes[2].Descricao);
    }

    [Fact]
    public void Le_ofx2_xml_utf8()
    {
        var xml = """
            <?xml version="1.0" encoding="UTF-8"?><?OFX OFXHEADER="200" VERSION="211"?>
            <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKACCTFROM><BANKID>260</BANKID><ACCTID>998877</ACCTID></BANKACCTFROM>
            <BANKTRANLIST><DTSTART>20261201</DTSTART><DTEND>20261231</DTEND>
            <STMTTRN><TRNTYPE>CREDIT</TRNTYPE><DTPOSTED>20261215</DTPOSTED><TRNAMT>80.10</TRNAMT><FITID>abc-1</FITID>
            <NAME>Transferência recebida</NAME><MEMO>FULANO DE TESTE 52998224725</MEMO></STMTTRN>
            </BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
            """;
        var ofx = LeitorOfx.Ler(Encoding.UTF8.GetBytes(xml));
        var t = Assert.Single(ofx.Transacoes);
        Assert.Equal("abc-1", t.FitId);
        Assert.Equal(80.10m, t.Valor);
        Assert.Equal("Transferência recebida - FULANO DE TESTE 52998224725", t.Descricao);
        Assert.Equal("998877", ofx.Conta);
    }

    [Fact]
    public void Recusa_arquivo_que_nao_e_ofx() =>
        Assert.Throws<InvalidOperationException>(() => LeitorOfx.Ler(Encoding.UTF8.GetBytes("data;valor\n01/12;10,00")));
}
