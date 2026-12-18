using System.Collections.ObjectModel;
using System.Windows;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Linha da lista de acessos.</summary>
public record AcessoItemVm(AcessoNfse Acesso)
{
    public string Usuario => Acesso.Usuario?.Login ?? "";
    public string Tipo => Acesso.Usuario?.TipoAcesso == TipoAcesso.Externo ? "Externo" : "Colaborador";
    public string Emissor => Acesso.Emissor?.RazaoSocial ?? "Todos os CNPJs";
    public string Perfil => AcessoNfseService.TextoPerfil(Acesso.Perfil);
    public string Validade => Acesso.ValidoAte is { } d
        ? (d.Date < DateTime.Today ? $"Venceu em {d:dd/MM/yyyy}" : $"Até {d:dd/MM/yyyy}")
        : "Sem prazo";
    public bool Vencido => !Acesso.Vigente(DateTime.Today);
    public string? Observacao => Acesso.Observacao;
    public string Concedido => $"{Acesso.CriadoEm:dd/MM/yyyy}{(Acesso.CriadoPor is null ? "" : " por " + Acesso.CriadoPor)}";
}

/// <summary>Configuração › Acessos: membros, perfis e acesso compartilhado com terceiros (contador).</summary>
public partial class AcessosNfseViewModel(
    AcessoNfseService acessoService,
    EmissorNfseService emissorService,
    SessaoService sessao) : ObservableObject
{
    public ObservableCollection<AcessoItemVm> Acessos { get; } = [];
    public ObservableCollection<Usuario> Membros { get; } = [];
    public ObservableCollection<KeyValuePair<int?, string>> Emissores { get; } = [];

    public IReadOnlyList<KeyValuePair<PerfilNfse, string>> Perfis { get; } =
        Enum.GetValues<PerfilNfse>().Select(p => new KeyValuePair<PerfilNfse, string>(p, AcessoNfseService.TextoPerfil(p))).ToList();

    [ObservableProperty] private AcessoItemVm? _selecionado;
    [ObservableProperty] private Usuario? _membro;
    [ObservableProperty] private int? _emissorId;
    [ObservableProperty] private PerfilNfse _perfil = PerfilNfse.Consulta;
    [ObservableProperty] private DateTime? _validoAte;
    [ObservableProperty] private string? _observacao;
    [ObservableProperty] private string _resumo = string.Empty;

    public async Task CarregarAsync()
    {
        try
        {
            var membro = Membro?.Id;
            var membros = await acessoService.GetMembrosAsync();
            Membros.Clear();
            foreach (var m in membros) Membros.Add(m);
            Membro = Membros.FirstOrDefault(m => m.Id == membro);

            var emissores = await emissorService.GetTodosAsync();
            Emissores.Clear();
            Emissores.Add(new(null, "Todos os CNPJs (inclusive os novos)"));
            foreach (var e in emissores) Emissores.Add(new(e.Id, e.RazaoSocial));

            await CarregarListaAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    private async Task CarregarListaAsync()
    {
        var lista = await acessoService.ListarAsync();
        Acessos.Clear();
        foreach (var a in lista) Acessos.Add(new AcessoItemVm(a));
        var externos = lista.Where(a => a.Usuario?.TipoAcesso == TipoAcesso.Externo).Select(a => a.UsuarioId).Distinct().Count();
        Resumo = lista.Count == 0
            ? "Nenhum acesso concedido. Administradores já podem tudo; colaboradores sem acesso não veem as notas fiscais."
            : $"{lista.Count} acesso(s) · {externos} usuário(s) externo(s)";
    }

    partial void OnSelecionadoChanged(AcessoItemVm? value)
    {
        if (value is null) return;
        Membro = Membros.FirstOrDefault(m => m.Id == value.Acesso.UsuarioId);
        EmissorId = value.Acesso.EmissorId;
        Perfil = value.Acesso.Perfil;
        ValidoAte = value.Acesso.ValidoAte;
        Observacao = value.Acesso.Observacao;
    }

    [RelayCommand]
    private async Task ConcederAsync()
    {
        if (Membro is null)
        {
            NotaAcoes.Aviso("Escolha o usuário. Para um contador, crie antes um usuário do tipo Externo em Administração › Usuários.");
            return;
        }
        try
        {
            sessao.Nfse.Exigir(0, AcaoNfse.Configurar);
            await acessoService.ConcederAsync(Membro.Id, EmissorId, Perfil, ValidoAte, Observacao, sessao.NomeUsuario);
            await CarregarListaAsync();
            Selecionado = Acessos.FirstOrDefault(a => a.Acesso.UsuarioId == Membro.Id && a.Acesso.EmissorId == EmissorId);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task RevogarAsync()
    {
        if (Selecionado is not { } item) return;
        if (MessageBox.Show($"Revogar o acesso de {item.Usuario} a {item.Emissor}?", "Revogar acesso",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            sessao.Nfse.Exigir(0, AcaoNfse.Configurar);
            await acessoService.RevogarAsync(item.Acesso.Id, sessao.NomeUsuario);
            Selecionado = null;
            await CarregarListaAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private void Novo()
    {
        Selecionado = null;
        Membro = null;
        EmissorId = null;
        Perfil = PerfilNfse.Consulta;
        ValidoAte = null;
        Observacao = null;
    }
}

/// <summary>Configuração › Auditoria: quem fez o quê nas notas fiscais.</summary>
public partial class AuditoriaNfseViewModel(
    AuditoriaNfseService auditoriaService,
    EmissorNfseService emissorService) : ObservableObject
{
    public ObservableCollection<LinhaAuditoria> Linhas { get; } = [];
    public ObservableCollection<KeyValuePair<int?, string>> Emissores { get; } = [];

    public IReadOnlyList<KeyValuePair<AcaoAuditoriaNfse?, string>> Acoes { get; } =
        new[] { new KeyValuePair<AcaoAuditoriaNfse?, string>(null, "Todas as ações") }
            .Concat(Enum.GetValues<AcaoAuditoriaNfse>().Select(a => new KeyValuePair<AcaoAuditoriaNfse?, string>(a, Auditoria.TextoAcao(a))))
            .ToList();

    [ObservableProperty] private int? _emissorId;
    [ObservableProperty] private DateTime? _de = DateTime.Today.AddDays(-30);
    [ObservableProperty] private DateTime? _ate = DateTime.Today;
    [ObservableProperty] private string _usuario = string.Empty;
    [ObservableProperty] private AcaoAuditoriaNfse? _acao;
    [ObservableProperty] private string _resumo = string.Empty;

    public async Task CarregarAsync()
    {
        try
        {
            if (Emissores.Count == 0)
            {
                Emissores.Add(new(null, "Todos os emissores"));
                foreach (var e in await emissorService.GetTodosAsync()) Emissores.Add(new(e.Id, e.RazaoSocial));
            }
            await BuscarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task BuscarAsync()
    {
        try
        {
            var linhas = await auditoriaService.BuscarAsync(new FiltroAuditoria(EmissorId, De, Ate, Usuario, Acao));
            Linhas.Clear();
            foreach (var l in linhas) Linhas.Add(l);
            Resumo = linhas.Count == 0 ? "Nenhum registro com esses filtros."
                : $"{linhas.Count} registro(s)" + (linhas.Count >= 2000 ? " · mostrando os 2.000 mais recentes" : "");
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }
}
