using System.Collections.ObjectModel;
using System.Windows.Threading;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Item de "Precisa de você", com o botão que leva à correção.</summary>
public class PendenciaItemVm(PendenciaNfse p, bool isAdmin)
{
    public PendenciaNfse Pendencia { get; } = p;
    public string Titulo => p.Titulo;
    public string Detalhe => p.Detalhe;
    public string? Dica => p.Dica;
    public GravidadePendencia Gravidade => p.Gravidade;

    public string Icone => p.Gravidade switch
    {
        GravidadePendencia.Bloqueio => "AlertOctagonOutline",
        GravidadePendencia.Atencao => "AlertOutline",
        _ => "InformationOutline",
    };

    public string? TextoAcao => p.Tipo switch
    {
        TipoPendencia.NotaRejeitada or TipoPendencia.NotaComErro => "CORRIGIR",
        TipoPendencia.CancelamentoFalhou => "VER NOTA",
        TipoPendencia.FilaParada => "VER FILA",
        _ when p.EmissorId is not null => isAdmin ? "CONFIGURAR" : null,
        _ => null,
    };

    public bool TemAcao => TextoAcao is not null;
}

/// <summary>Notas Fiscais › Visão geral: cartões do mês, 12 meses, fila e pendências.</summary>
public partial class PainelNfseViewModel : ObservableObject
{
    private readonly EmissorNfseService _emissorService;
    private readonly ConsultaNfseService _consultaService;
    private readonly SessaoService _sessao;
    private readonly DispatcherTimer _timer;
    private static readonly System.Globalization.CultureInfo PtBr = new("pt-BR");

    public PainelNfseViewModel(EmissorNfseService emissorService, ConsultaNfseService consultaService, SessaoService sessao)
    {
        _emissorService = emissorService;
        _consultaService = consultaService;
        _sessao = sessao;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += async (_, _) => await AtualizarAsync();
    }

    // Navegação (definida pelo MainViewModel)
    public Func<int, Task>? AbrirCorrecao { get; set; }
    public Func<int, Task>? AbrirNota { get; set; }
    public Func<Task>? AbrirFila { get; set; }
    public Func<Task>? AbrirConfiguracao { get; set; }

    [ObservableProperty] private bool _isLoading;
    public ObservableCollection<KeyValuePair<int?, string>> Emissores { get; } = [];
    public ObservableCollection<PendenciaItemVm> Pendencias { get; } = [];

    [ObservableProperty] private int? _emissorId;
    [ObservableProperty] private DateTime _referencia = DateTime.Today;

    // Cartões
    [ObservableProperty] private string _tituloMes = string.Empty;
    [ObservableProperty] private decimal _valorAutorizado;
    [ObservableProperty] private string _variacao = string.Empty;
    [ObservableProperty] private bool _variacaoPositiva = true;
    [ObservableProperty] private int _qtdeAutorizadas;
    [ObservableProperty] private decimal _ticketMedio;
    [ObservableProperty] private decimal _issAPagar;
    [ObservableProperty] private decimal _issRetido;
    [ObservableProperty] private decimal _tributos;
    [ObservableProperty] private int _qtdeCanceladas;
    [ObservableProperty] private decimal _valorCancelado;

    // Fila
    [ObservableProperty] private int _filaNaFila;
    [ObservableProperty] private int _filaTransmitindo;
    [ObservableProperty] private int _filaRetentativa;
    [ObservableProperty] private string _filaTexto = string.Empty;
    [ObservableProperty] private string? _filaErro;

    [ObservableProperty] private bool _semPendencias;

    // Gráfico
    [ObservableProperty] private ISeries[] _serie12Meses = [];
    [ObservableProperty] private Axis[] _eixoX = [];
    [ObservableProperty] private Axis[] _eixoY = [];

    partial void OnEmissorIdChanged(int? value) => _ = AtualizarAsync();
    partial void OnReferenciaChanged(DateTime value) => _ = AtualizarAsync();

    public async Task CarregarAsync()
    {
        if (Emissores.Count == 0)
        {
            if (_sessao.Nfse.VeTodos) Emissores.Add(new(null, "Todos os emissores"));
            foreach (var e in _sessao.Nfse.Filtrar(await _emissorService.GetTodosAsync(somenteAtivos: true), AcaoNfse.Ver))
                Emissores.Add(new(e.Id, e.RazaoSocial));
            if (!_sessao.Nfse.VeTodos && EmissorId is null && Emissores.Count > 0)
            {
                EmissorId = Emissores[0].Key; // dispara a atualização
                return;
            }
        }
        await AtualizarAsync();
    }

    [RelayCommand]
    private void MesAnterior() => Referencia = Referencia.AddMonths(-1);

    [RelayCommand]
    private void ProximoMes() => Referencia = Referencia.AddMonths(1);

    [RelayCommand]
    private async Task AtualizarAsync()
    {
        if (!_sessao.Nfse.VeTodos && (EmissorId is not { } e || !_sessao.Nfse.Pode(e, AcaoNfse.Ver))) return;
        IsLoading = true;
        try
        {
            var painel = await _consultaService.GetPainelAsync(EmissorId, Referencia);
            var mes = painel.MesAtual;
            var ant = painel.MesAnterior;

            TituloMes = new DateTime(mes.Ano, mes.Mes, 1).ToString("MMMM 'de' yyyy", PtBr);
            ValorAutorizado = mes.ValorAutorizado;
            QtdeAutorizadas = mes.QtdeAutorizadas;
            TicketMedio = mes.TicketMedio;
            IssAPagar = mes.IssAPagar;
            IssRetido = mes.IssRetido;
            Tributos = mes.TributosEstimados;
            QtdeCanceladas = mes.QtdeCanceladas;
            ValorCancelado = mes.ValorCancelado;
            if (ant.ValorAutorizado == 0)
            {
                Variacao = mes.ValorAutorizado == 0 ? "sem notas no mês anterior" : "sem base no mês anterior";
                VariacaoPositiva = true;
            }
            else
            {
                var pct = (mes.ValorAutorizado - ant.ValorAutorizado) / ant.ValorAutorizado * 100m;
                VariacaoPositiva = pct >= 0;
                Variacao = $"{(pct >= 0 ? "▲" : "▼")} {Math.Abs(pct):0.#}% sobre o mês anterior";
            }

            var f = painel.Fila;
            FilaNaFila = f.NaFila;
            FilaTransmitindo = f.Transmitindo;
            FilaRetentativa = f.EmRetentativa;
            FilaErro = f.ErroWorker;
            FilaTexto = f.MaisAntigaDesde is { } desde
                ? $"Mais antiga aguardando desde {desde:dd/MM HH:mm}"
                : "Fila vazia: tudo transmitido.";

            Pendencias.Clear();
            foreach (var p in painel.Pendencias) Pendencias.Add(new PendenciaItemVm(p, _sessao.IsAdmin));
            SemPendencias = Pendencias.Count == 0;

            MontarGrafico(painel.Ultimos12Meses);

            // Atualiza sozinho enquanto houver nota na fila.
            var pendentes = f.NaFila + f.Transmitindo > 0;
            if (pendentes && !_timer.IsEnabled) _timer.Start();
            if (!pendentes && _timer.IsEnabled) _timer.Stop();
        }
        catch (Exception ex)
        {
            _timer.Stop();
            NotaAcoes.Aviso(ex.Message);
        }
        finally { IsLoading = false; }
    }

    private void MontarGrafico(IReadOnlyList<PontoMensal> pontos)
    {
        Serie12Meses =
        [
            new ColumnSeries<decimal>
            {
                Name = "Valor autorizado",
                Values = pontos.Select(p => p.Valor).ToArray(),
                Fill = new SolidColorPaint(SKColor.Parse("#378add")),
                MaxBarWidth = 36,
                YToolTipLabelFormatter = p => p.Coordinate.PrimaryValue.ToString("C2", PtBr),
            },
        ];
        var rotulos = new SolidColorPaint(SKColor.Parse("#6B7280"));
        EixoX = [new Axis { Labels = pontos.Select(p => p.Rotulo).ToArray(), TextSize = 11, LabelsPaint = rotulos }];
        EixoY = [new Axis { Labeler = v => v.ToString("C0", PtBr), TextSize = 11, MinLimit = 0, LabelsPaint = rotulos }];
    }

    [RelayCommand]
    private async Task ResolverAsync(PendenciaItemVm? item)
    {
        if (item is null) return;
        var p = item.Pendencia;
        switch (p.Tipo)
        {
            case TipoPendencia.NotaRejeitada or TipoPendencia.NotaComErro when p.NotaId is { } id && AbrirCorrecao is not null:
                await AbrirCorrecao(id);
                break;
            case TipoPendencia.CancelamentoFalhou when p.NotaId is { } id && AbrirNota is not null:
                await AbrirNota(id);
                break;
            case TipoPendencia.FilaParada when AbrirFila is not null:
                await AbrirFila();
                break;
            default:
                if (p.EmissorId is not null && _sessao.IsAdmin && AbrirConfiguracao is not null) await AbrirConfiguracao();
                break;
        }
    }

    /// <summary>Para o timer ao sair da tela.</summary>
    public void Pausar() => _timer.Stop();
}
