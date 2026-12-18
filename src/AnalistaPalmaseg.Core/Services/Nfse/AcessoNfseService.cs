using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Ações das telas de notas fiscais, para checar permissão.</summary>
public enum AcaoNfse
{
    /// <summary>Ver notas e painel, baixar XML/DANFSe, pacote do contador.</summary>
    Ver = 1,
    /// <summary>Emitir, corrigir rejeitada, importar extrato e emitir em lote.</summary>
    Emitir = 2,
    /// <summary>Cancelar e substituir.</summary>
    Cancelar = 3,
    /// <summary>Emissores, certificado, alíquota, serviços, tomadores, acessos e auditoria (só administrador).</summary>
    Configurar = 4,
}

/// <summary>O que o usuário logado pode fazer em cada CNPJ. Carregado no login.</summary>
public sealed class PermissoesNfse
{
    private readonly bool _admin;
    private readonly PerfilNfse? _todos;
    private readonly IReadOnlyDictionary<int, PerfilNfse> _porEmissor;

    private PermissoesNfse(bool admin, PerfilNfse? todos, IReadOnlyDictionary<int, PerfilNfse> porEmissor)
    {
        _admin = admin;
        _todos = todos;
        _porEmissor = porEmissor;
    }

    public static PermissoesNfse Administrador { get; } = new(true, PerfilNfse.Completo, new Dictionary<int, PerfilNfse>());
    public static PermissoesNfse Nenhuma { get; } = new(false, null, new Dictionary<int, PerfilNfse>());

    public static PermissoesNfse De(IEnumerable<AcessoNfse> acessos, DateTime hoje)
    {
        var vigentes = acessos.Where(a => a.Vigente(hoje)).ToList();
        var todos = vigentes.Where(a => a.EmissorId is null).Select(a => (PerfilNfse?)a.Perfil).Max();
        var porEmissor = vigentes.Where(a => a.EmissorId is not null)
            .GroupBy(a => a.EmissorId!.Value)
            .ToDictionary(g => g.Key, g => g.Max(a => a.Perfil));
        return new PermissoesNfse(false, todos, porEmissor);
    }

    public bool IsAdmin => _admin;

    /// <summary>Vê todos os CNPJs (administrador ou acesso a "todos"): pode filtrar por "Todos os emissores".</summary>
    public bool VeTodos => _admin || _todos is not null;

    /// <summary>Perfil no CNPJ: o maior entre o acesso a "todos" e o acesso ao próprio CNPJ.</summary>
    public PerfilNfse? PerfilEm(int emissorId)
    {
        if (_admin) return PerfilNfse.Completo;
        var proprio = _porEmissor.TryGetValue(emissorId, out var p) ? p : (PerfilNfse?)null;
        return (proprio, _todos) switch
        {
            (null, var t) => t,
            (var x, null) => x,
            var (x, t) => x > t ? x : t,
        };
    }

    public bool Pode(int emissorId, AcaoNfse acao) =>
        acao == AcaoNfse.Configurar ? _admin : PerfilEm(emissorId) is { } p && p >= Minimo(acao);

    /// <summary>Se a ação vale em pelo menos um CNPJ (para mostrar ou esconder menus).</summary>
    public bool PodeEmAlgum(AcaoNfse acao) =>
        acao == AcaoNfse.Configurar
            ? _admin
            : _admin || _todos >= Minimo(acao) || _porEmissor.Values.Any(p => p >= Minimo(acao));

    public List<EmissorNfse> Filtrar(IEnumerable<EmissorNfse> emissores, AcaoNfse acao) =>
        emissores.Where(e => Pode(e.Id, acao)).ToList();

    public void Exigir(int emissorId, AcaoNfse acao)
    {
        if (!Pode(emissorId, acao))
            throw new InvalidOperationException(acao switch
            {
                AcaoNfse.Emitir => "Você não tem permissão para emitir notas deste CNPJ.",
                AcaoNfse.Cancelar => "Você não tem permissão para cancelar ou substituir notas deste CNPJ.",
                AcaoNfse.Configurar => "Só administradores alteram a configuração das notas fiscais.",
                _ => "Você não tem acesso às notas deste CNPJ.",
            });
    }

    private static PerfilNfse Minimo(AcaoNfse acao) => acao switch
    {
        AcaoNfse.Ver => PerfilNfse.Consulta,
        AcaoNfse.Emitir => PerfilNfse.Emissao,
        _ => PerfilNfse.Completo,
    };
}

/// <summary>Membros e perfis das notas fiscais, incluindo o acesso compartilhado com terceiros (contador).</summary>
public class AcessoNfseService(IDbContextFactory<AppDbContext> contextFactory)
{
    public static string TextoPerfil(PerfilNfse perfil) => perfil switch
    {
        PerfilNfse.Consulta => "Consulta (ver e baixar)",
        PerfilNfse.Emissao => "Emissão (ver, emitir e importar)",
        _ => "Completo (também cancelar e substituir)",
    };

    public async Task<PermissoesNfse> CarregarAsync(Usuario? usuario, DateTime? hoje = null)
    {
        if (usuario is null || !usuario.Ativo) return PermissoesNfse.Nenhuma;
        if (usuario.TipoAcesso == TipoAcesso.Administrador) return PermissoesNfse.Administrador;
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var acessos = await ctx.AcessosNfse.AsNoTracking().Where(a => a.UsuarioId == usuario.Id).ToListAsync();
        return PermissoesNfse.De(acessos, hoje ?? DateTime.Today);
    }

    public async Task<List<AcessoNfse>> ListarAsync()
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var lista = await ctx.AcessosNfse.AsNoTracking()
            .Include(a => a.Usuario).Include(a => a.Emissor)
            .OrderBy(a => a.Usuario!.Login).ThenBy(a => a.Emissor != null ? a.Emissor.RazaoSocial : "")
            .ToListAsync();
        foreach (var a in lista) a.Usuario!.SenhaHash = "";
        return lista;
    }

    /// <summary>Quem pode receber acesso: colaboradores e externos ativos (administrador já pode tudo).</summary>
    public async Task<List<Usuario>> GetMembrosAsync()
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.Usuarios.AsNoTracking()
            .Where(u => u.Ativo && u.TipoAcesso != TipoAcesso.Administrador)
            .OrderBy(u => u.Login)
            .Select(u => new Usuario { Id = u.Id, Login = u.Login, TipoAcesso = u.TipoAcesso, Ativo = u.Ativo })
            .ToListAsync();
    }

    /// <summary>Concede ou atualiza o acesso do usuário ao CNPJ (ou a todos).</summary>
    public async Task<AcessoNfse> ConcederAsync(int usuarioId, int? emissorId, PerfilNfse perfil, DateTime? validoAte,
        string? observacao, string? quem)
    {
        if (!Enum.IsDefined(perfil)) throw new InvalidOperationException("Perfil inválido.");
        if (validoAte is { } v && v.Date < DateTime.Today)
            throw new InvalidOperationException("A validade não pode ser uma data passada.");

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var usuario = await ctx.Usuarios.AsNoTracking().FirstOrDefaultAsync(u => u.Id == usuarioId)
                      ?? throw new InvalidOperationException("Usuário não encontrado.");
        if (usuario.TipoAcesso == TipoAcesso.Administrador)
            throw new InvalidOperationException($"{usuario.Login} é administrador e já tem acesso completo a todos os CNPJs.");
        EmissorNfse? emissor = null;
        if (emissorId is not null)
            emissor = await ctx.EmissoresNfse.FirstOrDefaultAsync(e => e.Id == emissorId)
                      ?? throw new InvalidOperationException("Emissor não encontrado.");

        var acesso = await ctx.AcessosNfse.FirstOrDefaultAsync(a => a.UsuarioId == usuarioId && a.EmissorId == emissorId);
        var novo = acesso is null;
        acesso ??= new AcessoNfse { UsuarioId = usuarioId, EmissorId = emissorId, CriadoEm = DateTime.Now, CriadoPor = quem };
        acesso.Perfil = perfil;
        acesso.ValidoAte = validoAte?.Date;
        acesso.Observacao = string.IsNullOrWhiteSpace(observacao) ? null : observacao.Trim();
        if (novo) ctx.AcessosNfse.Add(acesso);

        var alvo = emissor is null ? "todos os CNPJs" : $"{emissor.RazaoSocial} ({Auditoria.Cnpj(emissor.Cnpj)})";
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.AcessoConcedido, quem,
            $"{(novo ? "Acesso concedido" : "Acesso alterado")}: {usuario.Login}{(usuario.TipoAcesso == TipoAcesso.Externo ? " (externo)" : "")} " +
            $"em {alvo}, perfil {TextoPerfil(perfil)}{(validoAte is { } d ? $", até {d:dd/MM/yyyy}" : "")}.",
            emissor: emissor);
        try
        {
            await ctx.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException("Este acesso acabou de ser criado em outra estação. Recarregue a lista.");
        }
        return acesso;
    }

    public async Task RevogarAsync(int acessoId, string? quem)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var acesso = await ctx.AcessosNfse.Include(a => a.Usuario).Include(a => a.Emissor).FirstOrDefaultAsync(a => a.Id == acessoId);
        if (acesso is null) return;
        ctx.AcessosNfse.Remove(acesso);
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.AcessoRevogado, quem,
            $"Acesso revogado: {acesso.Usuario!.Login} em {(acesso.Emissor is null ? "todos os CNPJs" : acesso.Emissor.RazaoSocial)}.",
            emissor: acesso.Emissor);
        await ctx.SaveChangesAsync();
    }
}
