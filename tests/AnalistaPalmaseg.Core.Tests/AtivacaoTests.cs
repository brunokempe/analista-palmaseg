using AnalistaPalmaseg.Core.Services.Nfse;
using AnalistaPalmaseg.Core.Utils;

namespace AnalistaPalmaseg.Core.Tests;

public class AtivacaoTests
{
    [Theory]
    [InlineData("11.222.333/0001-81", true)]
    [InlineData("11222333000182", false)]
    [InlineData("00000000000000", false)]
    public void Cnpj(string cnpj, bool valido) => Assert.Equal(valido, DocumentoFiscal.CnpjValido(cnpj));

    [Theory]
    [InlineData("529.982.247-25", true)]
    [InlineData("52998224726", false)]
    [InlineData("11111111111", false)]
    public void Cpf(string cpf, bool valido) => Assert.Equal(valido, DocumentoFiscal.CpfValido(cpf));

    [Fact]
    public void Protetor_cifra_e_decifra()
    {
        var p = new ProtetorSegredos(new NfseOptions { ChaveMestra = ProtetorSegredos.GerarChave() });
        var cifrado = p.CifrarTexto("segredo");
        Assert.DoesNotContain((byte)'s', cifrado.Skip(28));
        Assert.Equal("segredo", p.DecifrarTexto(cifrado));
    }

    [Fact]
    public void Protetor_sem_chave_falha_com_mensagem()
    {
        var p = new ProtetorSegredos(new NfseOptions());
        Assert.False(p.Configurado);
        var ex = Assert.Throws<InvalidOperationException>(() => p.CifrarTexto("x"));
        Assert.Contains("Nfse:ChaveMestra", ex.Message);
    }

    [Fact]
    public void Certificado_le_cnpj_do_san()
    {
        var info = CertificadoDigital.Ler(CertificadoTeste.GerarPfx(), CertificadoTeste.Senha);
        Assert.Equal(CertificadoTeste.CnpjTeste, info.Cnpj);
        Assert.StartsWith("EMPRESA TESTE", info.Titular);
    }

    [Fact]
    public void Certificado_le_cnpj_do_cn_quando_sem_san()
    {
        var info = CertificadoDigital.Ler(CertificadoTeste.GerarPfx(comSan: false), CertificadoTeste.Senha);
        Assert.Equal(CertificadoTeste.CnpjTeste, info.Cnpj);
    }

    [Fact]
    public void Certificado_senha_errada()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            CertificadoDigital.Ler(CertificadoTeste.GerarPfx(), "errada"));
        Assert.Contains("senha", ex.Message);
    }

    [Fact]
    public void Calculos_de_valores()
    {
        Assert.Equal(2.16m, NfseRegras.TributosEstimados(215.96m, 0m, 1m));
        Assert.Equal(4.00m, NfseRegras.ValorIss(210m, 10m, 2m));
        Assert.Equal(196.00m, NfseRegras.ValorLiquido(210m, 10m, 4m, issRetido: true));
        Assert.Equal(200.00m, NfseRegras.ValorLiquido(210m, 10m, 4m, issRetido: false));
    }
}
