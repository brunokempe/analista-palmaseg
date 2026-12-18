using System.Collections.ObjectModel;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Linha do histórico de eventos no detalhe da nota.</summary>
public record EventoItemVm(string Tipo, string Situacao, DateTime Data, string? Motivo, string? Por, string? Erro);

/// <summary>Notas Fiscais › Notas: lista com filtros, totais, detalhe e ações.</summary>
public partial class NotasNfseViewModel(
    EmissorNfseService emissorService,
    ConsultaNfseService consultaService,
    NotaFiscalService notaService,
    SessaoService sessao) : ObservableObject
{
    /// <summary>Abre "Emitir nota" em modo correção (definido pelo MainViewModel).</summary>
    public Func<int, Task>? AbrirCorrecao { get; set; }
    /// <summary>Abre "Emitir nota" em modo substituição (definido pelo MainViewModel).</summary>
    public Func<int, Task>? AbrirSubstituicao { get; set; }

    private static readonly IReadOnlyList<KeyValuePair<string, StatusNota[]>> SituacoesPadrao =
    [
        new("Todas", []),
        new("Autorizadas", [StatusNota.Autorizada]),
        new("Em andamento (fila)", [StatusNota.NaFila, StatusNota.Transmitindo]),
        new("Rejeitadas / com erro", [StatusNota.Rejeitada, StatusNota.Erro]),
        new("Canceladas", [StatusNota.Cancelada]),
        new("Substituídas", [StatusNota.Substituida]),
    ];

    public IReadOnlyList<KeyValuePair<string, StatusNota[]>> Situacoes => SituacoesPadrao;

    [ObservableProperty] private bool _isLoading;

    public ObservableCollection<KeyValuePair<int?, string>> Emissores { get; } = [];
    public ObservableCollection<NotaItemVm> Notas { get; } = [];
    public ObservableCollection<EventoItemVm> Eventos { get; } = [];

    // Filtros
    [ObservableProperty] private int? _emissorId;
    [ObservableProperty] private DateTime? _competenciaDe = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-2);
    [ObservableProperty] private DateTime? _competenciaAte = DateTime.Today;
    [ObservableProperty] private KeyValuePair<string, StatusNota[]> _situacao = SituacoesPadrao[0];
    [ObservableProperty] private string _busca = string.Empty;

    // Totais do que está na lista
    [ObservableProperty] private string _resumo = string.Empty;
    [ObservableProperty] private decimal _totalValor;
    [ObservableProperty] private decimal _totalIss;
    [ObservableProperty] private decimal _totalLiquido;

    // Detalhe
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TemDetalhe), nameof(PodeCancelar), nameof(PodeSubstituir), nameof(PodeCorrigir),
        nameof(TemDocumentos), nameof(StatusDetalhe), nameof(MensagemDetalhe), nameof(DicaDetalhe), nameof(Substituicao))]
    private NotaFiscalServico? _detalhe;

    [ObservableProperty] private NotaItemVm? _notaSelecionada;

    public bool TemDetalhe => Detalhe is not null;
    public bool PodeCancelar => Detalhe?.Status == StatusNota.Autorizada;
    public bool PodeSubstituir => Detalhe?.Status == StatusNota.Autorizada;
    public bool PodeCorrigir => Detalhe?.Status is StatusNota.Rejeitada or StatusNota.Erro;
    public bool TemDocumentos => Detalhe?.ChaveAcesso is not null;
    public string StatusDetalhe => Detalhe is null ? "" : NotaAcoes.TextoStatus(Detalhe);

    private ExplicacaoRejeicao? Explicacao => Detalhe is { Status: StatusNota.Rejeitada or StatusNota.Erro or StatusNota.NaFila, MensagemRejeicao: not null } d
        ? MensagensSefin.Explicar(d.CodigoRejeicao, d.MensagemRejeicao)
        : null;
    public string? MensagemDetalhe => Explicacao?.Mensagem ?? Detalhe?.Alertas;
    public string? DicaDetalhe => Explicacao?.Dica;

    public string? Substituicao => Detalhe?.NotaSubstituidaId is { } id
        ? $"Substitui a nota #{id} (motivo {Detalhe.CodigoMotivoSubstituicao}{(string.IsNullOrEmpty(Detalhe.MotivoSubstituicao) ? "" : ": " + Detalhe.MotivoSubstituicao)})"
        : null;

    // ── Carga ─────────────────────────────────────────────────────────

    public async Task CarregarAsync()
    {
        if (Emissores.Count == 0)
        {
            Emissores.Add(new(null, "Todos os emissores"));
            foreach (var e in await emissorService.GetTodosAsync(somenteAtivos: false))
                Emissores.Add(new(e.Id, e.RazaoSocial));
        }
        await BuscarAsync();
    }

    /// <summary>Abre a lista já filtrada numa nota (usado pela visão geral).</summary>
    public async Task MostrarNotaAsync(int notaId)
    {
        Busca = string.Empty;
        CompetenciaDe = null;
        CompetenciaAte = null;
        Situacao = SituacoesPadrao[0];
        await CarregarAsync();
        NotaSelecionada = Notas.FirstOrDefault(n => n.Id == notaId);
        if (NotaSelecionada is null) await CarregarDetalheAsync(notaId);
    }

    /// <summary>Abre a lista mostrando só o que está na fila.</summary>
    public async Task MostrarFilaAsync()
    {
        Busca = string.Empty;
        CompetenciaDe = null;
        CompetenciaAte = null;
        Situacao = SituacoesPadrao[2];
        await CarregarAsync();
    }

    [RelayCommand]
    private async Task BuscarAsync()
    {
        IsLoading = true;
        try
        {
            var selecionada = NotaSelecionada?.Id;
            var notas = await consultaService.BuscarAsync(new FiltroNotas(EmissorId, CompetenciaDe, CompetenciaAte,
                Situacao.Value, Busca));
            Notas.Clear();
            foreach (var n in notas) Notas.Add(new NotaItemVm(n));

            var validas = notas.Where(n => n.Status == StatusNota.Autorizada).ToList();
            TotalValor = validas.Sum(n => n.ValorServico);
            TotalIss = validas.Sum(n => n.ValorIss);
            TotalLiquido = validas.Sum(n => n.ValorLiquido);
            Resumo = notas.Count == 0
                ? "Nenhuma nota com esses filtros."
                : $"{notas.Count} nota(s) · {validas.Count} autorizada(s)" +
                  (notas.Count >= 2000 ? " · mostrando as 2.000 mais recentes; refine os filtros" : "");

            NotaSelecionada = Notas.FirstOrDefault(n => n.Id == selecionada);
            if (NotaSelecionada is null) Detalhe = null;
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task LimparFiltrosAsync()
    {
        EmissorId = null;
        CompetenciaDe = null;
        CompetenciaAte = null;
        Situacao = SituacoesPadrao[0];
        Busca = string.Empty;
        await BuscarAsync();
    }

    partial void OnNotaSelecionadaChanged(NotaItemVm? value)
    {
        if (value is null) return;
        _ = CarregarDetalheAsync(value.Id);
    }

    private async Task CarregarDetalheAsync(int id)
    {
        try
        {
            var nota = await notaService.GetAsync(id);
            Eventos.Clear();
            if (nota is not null)
                foreach (var e in nota.Eventos.OrderByDescending(e => e.CriadoEm))
                    Eventos.Add(new EventoItemVm(
                        e.Tipo == TipoEventoNfse.Cancelamento ? "Cancelamento" : "Cancelamento por substituição",
                        e.Status switch
                        {
                            StatusEventoNfse.Registrado => "Registrado",
                            StatusEventoNfse.Rejeitado => "Rejeitado",
                            StatusEventoNfse.Erro => "Erro",
                            _ => "Pendente",
                        },
                        e.RegistradoEm ?? e.CriadoEm,
                        e.Motivo, e.SolicitadoPor,
                        e.MensagemErro));
            Detalhe = nota;
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    // ── Ações ─────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task AbrirDanfseAsync()
    {
        if (Detalhe is null) return;
        IsLoading = true;
        try { await NotaAcoes.AbrirDanfseAsync(notaService, Detalhe); }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task SalvarXmlAsync(string? qual)
    {
        if (Detalhe is null) return;
        try { await NotaAcoes.SalvarXmlAsync(notaService, Detalhe, qual); }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private void ConsultaPublica()
    {
        if (Detalhe is not null) NotaAcoes.ConsultaPublica(Detalhe);
    }

    [RelayCommand]
    private void CopiarChave()
    {
        if (Detalhe is not null) NotaAcoes.CopiarChave(Detalhe);
    }

    [RelayCommand]
    private async Task CancelarAsync()
    {
        if (Detalhe is null || !PodeCancelar) return;
        try
        {
            if (await NotaAcoes.CancelarAsync(notaService, Detalhe, sessao.NomeUsuario)) await BuscarAsync();
            await CarregarDetalheAsync(Detalhe.Id);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task CorrigirAsync()
    {
        if (Detalhe is not null && PodeCorrigir && AbrirCorrecao is not null) await AbrirCorrecao(Detalhe.Id);
    }

    [RelayCommand]
    private async Task SubstituirAsync()
    {
        if (Detalhe is not null && PodeSubstituir && AbrirSubstituicao is not null) await AbrirSubstituicao(Detalhe.Id);
    }
}
