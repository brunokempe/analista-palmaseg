using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Tests;

public class PermissoesNfseTests
{
    private static readonly DateTime Hoje = new(2026, 12, 18);

    [Fact]
    public void Perfil_inclui_o_anterior_e_vale_so_no_cnpj_liberado()
    {
        var p = PermissoesNfse.De([new AcessoNfse { EmissorId = 1, Perfil = PerfilNfse.Emissao }], Hoje);
        Assert.True(p.Pode(1, AcaoNfse.Ver));
        Assert.True(p.Pode(1, AcaoNfse.Emitir));
        Assert.False(p.Pode(1, AcaoNfse.Cancelar));
        Assert.False(p.Pode(1, AcaoNfse.Configurar));
        Assert.False(p.Pode(2, AcaoNfse.Ver));
        Assert.True(p.PodeEmAlgum(AcaoNfse.Emitir));
        Assert.False(p.PodeEmAlgum(AcaoNfse.Cancelar));
    }

    [Fact]
    public void Acesso_a_todos_soma_com_o_do_cnpj_e_vence()
    {
        var p = PermissoesNfse.De(
        [
            new AcessoNfse { EmissorId = null, Perfil = PerfilNfse.Consulta, ValidoAte = Hoje },
            new AcessoNfse { EmissorId = 7, Perfil = PerfilNfse.Completo },
        ], Hoje);
        Assert.Equal(PerfilNfse.Consulta, p.PerfilEm(3));
        Assert.Equal(PerfilNfse.Completo, p.PerfilEm(7));

        var amanha = PermissoesNfse.De([new AcessoNfse { EmissorId = null, Perfil = PerfilNfse.Consulta, ValidoAte = Hoje }], Hoje.AddDays(1));
        Assert.Null(amanha.PerfilEm(3));
        Assert.False(amanha.PodeEmAlgum(AcaoNfse.Ver));
    }

    [Fact]
    public void Administrador_pode_tudo_e_sem_acesso_nada()
    {
        Assert.True(PermissoesNfse.Administrador.Pode(99, AcaoNfse.Configurar));
        Assert.False(PermissoesNfse.Nenhuma.PodeEmAlgum(AcaoNfse.Ver));
        var ex = Assert.Throws<InvalidOperationException>(() => PermissoesNfse.Nenhuma.Exigir(1, AcaoNfse.Cancelar));
        Assert.Contains("cancelar", ex.Message);
        var emissores = new[] { new EmissorNfse { Id = 1 }, new EmissorNfse { Id = 2 } };
        Assert.Equal([1], PermissoesNfse.De([new AcessoNfse { EmissorId = 1 }], Hoje).Filtrar(emissores, AcaoNfse.Ver).Select(e => e.Id));
    }
}
