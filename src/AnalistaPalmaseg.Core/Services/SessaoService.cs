using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services.Nfse;

namespace AnalistaPalmaseg.Core.Services;

public class SessaoService
{
    public Usuario? UsuarioAtual { get; private set; }
    public bool IsAdmin => UsuarioAtual?.TipoAcesso == TipoAcesso.Administrador;
    public string NomeUsuario => UsuarioAtual?.Login ?? string.Empty;
    /// <summary>Terceiro (ex.: contador): só enxerga as notas fiscais dos CNPJs liberados.</summary>
    public bool IsExterno => UsuarioAtual?.TipoAcesso == TipoAcesso.Externo;

    /// <summary>Permissões nas notas fiscais; o App carrega as de colaboradores e externos após o login.</summary>
    public PermissoesNfse Nfse { get; set; } = PermissoesNfse.Nenhuma;

    public void Iniciar(Usuario usuario)
    {
        UsuarioAtual = usuario;
        Nfse = usuario.TipoAcesso == TipoAcesso.Administrador ? PermissoesNfse.Administrador : PermissoesNfse.Nenhuma;
    }

    public void Encerrar()
    {
        UsuarioAtual = null;
        Nfse = PermissoesNfse.Nenhuma;
    }
}
