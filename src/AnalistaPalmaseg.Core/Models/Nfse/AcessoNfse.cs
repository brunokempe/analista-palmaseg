namespace AnalistaPalmaseg.Core.Models;

/// <summary>
/// O que um membro pode fazer nas notas fiscais de um CNPJ. Cada perfil inclui o anterior.
/// Administradores do gestor podem tudo em todos os CNPJs e não precisam de acesso.
/// </summary>
public enum PerfilNfse
{
    /// <summary>Ver notas e painel, baixar XML/DANFSe e gerar o pacote do contador.</summary>
    Consulta = 1,
    /// <summary>Consulta + emitir, corrigir rejeitadas e importar extratos.</summary>
    Emissao = 2,
    /// <summary>Emissão + cancelar e substituir notas.</summary>
    Completo = 3,
}

/// <summary>Acesso de um usuário (colaborador ou externo, ex.: contador) às notas de um CNPJ ou de todos.</summary>
public class AcessoNfse
{
    public int Id { get; set; }
    public int UsuarioId { get; set; }
    public Usuario? Usuario { get; set; }

    /// <summary>null = todos os CNPJs emissores, inclusive os cadastrados depois.</summary>
    public int? EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    public PerfilNfse Perfil { get; set; } = PerfilNfse.Consulta;

    /// <summary>Último dia do acesso (inclusive); null = sem prazo. Útil para acesso de terceiros.</summary>
    public DateTime? ValidoAte { get; set; }
    public string? Observacao { get; set; }

    public DateTime CriadoEm { get; set; }
    public string? CriadoPor { get; set; }

    public bool Vigente(DateTime hoje) => ValidoAte is null || ValidoAte.Value.Date >= hoje.Date;
}
