using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class CadastroTests
{
    [Fact]
    public void Tomador_tipo_vem_do_documento()
    {
        var t = new Tomador { Documento = "11.222.333/0001-81", Nome = " Seguradora Teste ", Uf = "sp" };
        CadastroNfseService.Normalizar(t);
        CadastroNfseService.Validar(t);
        Assert.Equal(TipoPessoa.Juridica, t.TipoPessoa);
        Assert.Equal("11222333000181", t.Documento);
        Assert.Equal("Seguradora Teste", t.Nome);
        Assert.Equal("SP", t.Uf);
    }

    [Fact]
    public void Tomador_cpf_invalido_recusado()
    {
        var t = new Tomador { Documento = "123.456.789-00", Nome = "Fulano" };
        CadastroNfseService.Normalizar(t);
        Assert.Throws<InvalidOperationException>(() => CadastroNfseService.Validar(t));
    }
}
