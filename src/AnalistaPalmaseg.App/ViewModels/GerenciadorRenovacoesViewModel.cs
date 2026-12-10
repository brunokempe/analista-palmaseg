using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using Microsoft.Win32;

namespace AnalistaPalmaseg.App.ViewModels;

public partial class GerenciadorRenovacoesViewModel : ObservableObject
{
    private readonly RelatorioRenovacaoService _service;
    private readonly FolhaAmarelaService _folhaService;
    private readonly AnexoService _anexoService;
    private readonly UsuarioService _usuarioService;
    private readonly ClienteService _clienteService;
    private readonly SessaoService _sessao;
    private List<RelatorioRenovacao> _todos = [];
    private ListCollectionView? _view;
    private CancellationTokenSource? _debounceCts;
    private int _mesFiltroAno;
    private int _mesFiltroMes;
    private readonly Dictionary<string, (int Year, int Month)> _mesLookup = [];
    private bool _filtroProdutorInicializado;

    [ObservableProperty] private ICollectionView? _registrosView;
    [ObservableProperty] private RelatorioRenovacao? _registroSelecionado;
    [ObservableProperty] private string _filtroTexto = string.Empty;
    [ObservableProperty] private string _mesSelecionado = "Todos";
    [ObservableProperty] private string _agrupamentoSelecionado = "Data de vencimento";
    [ObservableProperty] private string _novoProdutorEmMassa = string.Empty;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _resumo = string.Empty;

    public bool TemMarcados => _todos.Any(r => r.IsChecked);
    public int QuantidadeMarcados => _todos.Count(r => r.IsChecked);

    public const string SemProdutorDefinido = "(Sem produtor definido)";

    public ObservableCollection<string> StatusDisponiveis { get; } = [];
    public ObservableCollection<string> SeguradorasDisponiveis { get; } = [];
    public ObservableCollection<string> RamosDisponiveis { get; } = [];
    public ObservableCollection<string> VendedoresDisponiveis { get; } = [];
    public ObservableCollection<string> ProdutoresDisponiveis { get; } = [];
    public ObservableCollection<string> MesesDisponiveis { get; } = [];
    public ObservableCollection<string> UsuariosDisponiveis { get; } = [];

    public string[] TiposAgrupamento { get; } = ["Cliente", "Data de vencimento", "Vendedor", "Ramo", "Status"];

    // Chave do grupo de cada registro conforme o agrupamento atual (vazio vira "(Sem ...)").
    // Usada também pela ordenação por clique no cabeçalho, para manter os grupos contíguos.
    public string ChaveGrupo(RelatorioRenovacao r) => AgrupamentoSelecionado switch
    {
        "Data de vencimento" => r.VencimentoLabel,
        "Vendedor"           => ValorOuSem(r.VendedorPrincipal, "(Sem vendedor)"),
        "Ramo"               => ValorOuSem(r.Ramo, "(Sem ramo)"),
        "Status"             => ValorOuSem(r.Status, "(Sem status)"),
        _                    => r.NomeCliente ?? string.Empty,
    };

    // Ordem natural dos grupos: data cronológica ou ordem alfabética da chave.
    public int CompararGrupos(RelatorioRenovacao a, RelatorioRenovacao b) =>
        AgrupamentoSelecionado == "Data de vencimento"
            ? Nullable.Compare(a.VigenciaFinal, b.VigenciaFinal)
            : string.Compare(ChaveGrupo(a), ChaveGrupo(b), StringComparison.CurrentCultureIgnoreCase);

    // Ordem padrão das linhas dentro de cada grupo: vendedor de A a Z (sem vendedor por último).
    private static int CompararVendedor(RelatorioRenovacao a, RelatorioRenovacao b)
    {
        var va = a.VendedorPrincipal;
        var vb = b.VendedorPrincipal;
        var vazioA = string.IsNullOrWhiteSpace(va);
        var vazioB = string.IsNullOrWhiteSpace(vb);
        if (vazioA || vazioB) return vazioA == vazioB ? 0 : (vazioA ? 1 : -1);
        return string.Compare(va, vb, StringComparison.CurrentCultureIgnoreCase);
    }

    private static string ValorOuSem(string? valor, string vazio) =>
        string.IsNullOrWhiteSpace(valor) ? vazio : valor;

    private sealed class SemValorConverter(string vazio) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            ValorOuSem(value as string, vazio);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    // Filtros de múltipla seleção — vazio significa "sem filtro" (mostra todos)
    public ObservableCollection<string> StatusSelecionados { get; } = [];
    public ObservableCollection<string> SeguradorasSelecionadas { get; } = [];
    public ObservableCollection<string> RamosSelecionados { get; } = [];
    public ObservableCollection<string> VendedoresSelecionados { get; } = [];
    public ObservableCollection<string> ProdutoresSelecionados { get; } = [];

    public GerenciadorRenovacoesViewModel(
        RelatorioRenovacaoService service,
        FolhaAmarelaService folhaService,
        AnexoService anexoService,
        UsuarioService usuarioService,
        ClienteService clienteService,
        SessaoService sessao)
    {
        _service = service;
        _folhaService = folhaService;
        _anexoService = anexoService;
        _usuarioService = usuarioService;
        _clienteService = clienteService;
        _sessao = sessao;

        foreach (var colecao in new[]
                 { StatusSelecionados, SeguradorasSelecionadas, RamosSelecionados, VendedoresSelecionados, ProdutoresSelecionados })
            colecao.CollectionChanged += (_, _) => AplicarFiltro();
    }

    public async Task CarregarAsync()
    {
        IsLoading = true;
        try
        {
            _todos = await _service.GetTodosAsync();

            var clientes = await _clienteService.GetTodosAsync();
            var clientePorCpf = clientes
                .Where(c => !string.IsNullOrWhiteSpace(c.Cpf))
                .ToDictionary(c => c.Cpf, StringComparer.OrdinalIgnoreCase);

            foreach (var r in _todos)
            {
                if (r.DocumentoPrincipal != null &&
                    clientePorCpf.TryGetValue(r.DocumentoPrincipal, out var cliente))
                {
                    r.ClienteObservacoes = cliente.Observacoes;
                    r.ClienteHistorico   = cliente.Historico;
                    if (!string.IsNullOrWhiteSpace(cliente.Nome))
                        r.NomeCliente = cliente.Nome;
                }
            }

            var status = await _service.GetStatusDistinctAsync();
            StatusDisponiveis.Clear();
            foreach (var s in status) StatusDisponiveis.Add(s);

            var segs = await _service.GetSeguradorasDistinctAsync();
            SeguradorasDisponiveis.Clear();
            foreach (var s in segs) SeguradorasDisponiveis.Add(s);

            var ramos = await _service.GetRamosDistinctAsync();
            RamosDisponiveis.Clear();
            foreach (var r in ramos) RamosDisponiveis.Add(r);

            var vends = await _service.GetVendedoresDistinctAsync();
            VendedoresDisponiveis.Clear();
            foreach (var s in vends) VendedoresDisponiveis.Add(s);

            var prods = await _service.GetNovoProdutorDistinctAsync();
            ProdutoresDisponiveis.Clear();
            ProdutoresDisponiveis.Add(SemProdutorDefinido);
            foreach (var p in prods) ProdutoresDisponiveis.Add(p);

            if (!_filtroProdutorInicializado)
            {
                _filtroProdutorInicializado = true;
                ProdutoresSelecionados.Add(SemProdutorDefinido);
            }

            var usuarios = await _usuarioService.ListarAsync();
            UsuariosDisponiveis.Clear();
            UsuariosDisponiveis.Add(string.Empty);
            foreach (var u in usuarios.Where(u => u.Ativo))
                UsuariosDisponiveis.Add(u.Login);
            // Opção pseudo-produtor: marca que o seguro não será renovado.
            // Some da tela Apólices > Renovações (AcompanhamentoRenovacoesViewModel filtra por ela).
            UsuariosDisponiveis.Add("Cancelado");
            // Opção fixa para renovações recusadas pelo cliente (antes digitada à mão como
            // "Cancelado/Recusado", o que duplicava a lista de produtores).
            UsuariosDisponiveis.Add("Recusado");

            // Abas por mês de vencimento
            var cul = new CultureInfo("pt-BR");
            _mesLookup.Clear();
            var meses = _todos
                .Where(r => r.VigenciaFinal.HasValue)
                .Select(r => new { r.VigenciaFinal!.Value.Year, r.VigenciaFinal!.Value.Month })
                .Distinct()
                .OrderBy(m => m.Year).ThenBy(m => m.Month)
                .ToList();

            MesesDisponiveis.Clear();
            MesesDisponiveis.Add("Todos");
            foreach (var m in meses)
            {
                var raw = new DateTime(m.Year, m.Month, 1).ToString("MMMM/yyyy", cul);
                var label = raw.Length > 0 ? char.ToUpper(raw[0]) + raw.Substring(1) : raw;
                MesesDisponiveis.Add(label);
                _mesLookup[label] = (m.Year, m.Month);
            }

            var col = new ObservableCollection<RelatorioRenovacao>(_todos);
            _view = (ListCollectionView)CollectionViewSource.GetDefaultView(col);
            _view.Filter = FiltroItem;
            RegistrosView = _view;
            ConfigurarAgrupamento();

            // Abre sempre na aba do mês atual (não em "Todos"); se não houver registros
            // vencendo no mês corrente, cai para o mês mais recente disponível.
            if (MesesDisponiveis.Count > 1)
            {
                var hoje = DateTime.Today;
                var abaMesAtual = _mesLookup.FirstOrDefault(kv => kv.Value.Year == hoje.Year && kv.Value.Month == hoje.Month).Key;
                MesSelecionado = abaMesAtual ?? MesesDisponiveis[^1];
            }
            AtualizarResumo();
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── Filtros ────────────────────────────────────────────────────────────────

    partial void OnFiltroTextoChanged(string value)
    {
        _debounceCts?.Cancel();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        Task.Delay(300, token).ContinueWith(_ =>
        {
            if (token.IsCancellationRequested) return;
            Application.Current?.Dispatcher.Invoke(AplicarFiltro);
        }, TaskScheduler.Default);
    }

    // Deixar o produtor em massa vazio desmarca todos os registros.
    partial void OnNovoProdutorEmMassaChanged(string value)
    {
        if (!string.IsNullOrEmpty(value) || !_todos.Any(r => r.IsChecked)) return;
        foreach (var r in _todos) r.IsChecked = false;
        AtualizarResumo();
    }

    partial void OnAgrupamentoSelecionadoChanged(string value) => ConfigurarAgrupamento();

    // Define o agrupamento (por cliente ou por data de vencimento) e a ordenação
    // correspondente — o CustomSort determina também a ordem de exibição dos grupos,
    // já que o ListCollectionView cria cada grupo na ordem em que é encontrado ao
    // percorrer a lista ordenada.
    private void ConfigurarAgrupamento()
    {
        if (_view == null) return;

        _view.GroupDescriptions.Clear();

        if (AgrupamentoSelecionado == "Data de vencimento")
        {
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RelatorioRenovacao.VencimentoLabel)));
            _view.CustomSort = Comparer<object>.Create((a, b) =>
            {
                var ra = (RelatorioRenovacao)a;
                var rb = (RelatorioRenovacao)b;
                var cmpData = Nullable.Compare(ra.VigenciaFinal, rb.VigenciaFinal);
                if (cmpData != 0) return cmpData;
                var cmpVend = CompararVendedor(ra, rb);
                return cmpVend != 0 ? cmpVend : string.CompareOrdinal(ra.NomeCliente ?? string.Empty, rb.NomeCliente ?? string.Empty);
            });
        }
        else if (AgrupamentoSelecionado is "Vendedor" or "Ramo" or "Status")
        {
            var (caminho, vazio) = AgrupamentoSelecionado switch
            {
                "Vendedor" => (nameof(RelatorioRenovacao.VendedorPrincipal), "(Sem vendedor)"),
                "Ramo"     => (nameof(RelatorioRenovacao.Ramo), "(Sem ramo)"),
                _          => (nameof(RelatorioRenovacao.Status), "(Sem status)"),
            };
            _view.GroupDescriptions.Add(new PropertyGroupDescription(caminho, new SemValorConverter(vazio)));

            // Grupos em ordem alfabética; dentro de cada um, por vencimento e cliente.
            _view.CustomSort = Comparer<object>.Create((a, b) =>
            {
                var ra = (RelatorioRenovacao)a;
                var rb = (RelatorioRenovacao)b;
                var cmpGrupo = string.Compare(ChaveGrupo(ra), ChaveGrupo(rb), StringComparison.CurrentCultureIgnoreCase);
                if (cmpGrupo != 0) return cmpGrupo;
                if (AgrupamentoSelecionado != "Vendedor")
                {
                    var cmpVend = CompararVendedor(ra, rb);
                    if (cmpVend != 0) return cmpVend;
                }
                var cmpData = Nullable.Compare(ra.VigenciaFinal, rb.VigenciaFinal);
                return cmpData != 0 ? cmpData : string.CompareOrdinal(ra.NomeCliente ?? string.Empty, rb.NomeCliente ?? string.Empty);
            });
        }
        else
        {
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RelatorioRenovacao.NomeCliente)));

            // Grupos ordenados pelo vencimento mais próximo (crescente), e dentro de
            // cada grupo também por vencimento crescente.
            var menorVencimentoPorCliente = _todos
                .GroupBy(r => r.NomeCliente ?? string.Empty)
                .ToDictionary(g => g.Key, g => g.Min(r => r.VigenciaFinal));

            _view.CustomSort = Comparer<object>.Create((a, b) =>
            {
                var ra = (RelatorioRenovacao)a;
                var rb = (RelatorioRenovacao)b;
                var nomeA = ra.NomeCliente ?? string.Empty;
                var nomeB = rb.NomeCliente ?? string.Empty;
                if (nomeA != nomeB)
                {
                    var cmpGrupo = Nullable.Compare(menorVencimentoPorCliente[nomeA], menorVencimentoPorCliente[nomeB]);
                    return cmpGrupo != 0 ? cmpGrupo : string.CompareOrdinal(nomeA, nomeB);
                }
                return Nullable.Compare(ra.VigenciaFinal, rb.VigenciaFinal);
            });
        }

        _view.Refresh();
        AtualizarResumo();
    }

    partial void OnMesSelecionadoChanged(string value)
    {
        // O ListBox de abas pode zerar a seleção (value == null) momentaneamente enquanto
        // MesesDisponiveis é recarregado (ex.: durante CarregarAsync) — trata como "Todos".
        if (value == null || value == "Todos" || !_mesLookup.TryGetValue(value, out var mes))
        {
            _mesFiltroAno = 0;
            _mesFiltroMes = 0;
        }
        else
        {
            _mesFiltroAno = mes.Year;
            _mesFiltroMes = mes.Month;
        }
        AplicarFiltro();
    }

    private bool FiltroItem(object obj)
    {
        if (obj is not RelatorioRenovacao r) return false;

        if (_mesFiltroAno > 0)
        {
            if (!r.VigenciaFinal.HasValue ||
                r.VigenciaFinal.Value.Year != _mesFiltroAno ||
                r.VigenciaFinal.Value.Month != _mesFiltroMes)
                return false;
        }

        if (StatusSelecionados.Count > 0 && !StatusSelecionados.Contains(r.Status ?? string.Empty)) return false;
        if (SeguradorasSelecionadas.Count > 0 && !SeguradorasSelecionadas.Contains(r.Seguradora ?? string.Empty)) return false;
        if (RamosSelecionados.Count > 0 && !RamosSelecionados.Contains(r.Ramo ?? string.Empty)) return false;
        if (VendedoresSelecionados.Count > 0 && !VendedoresSelecionados.Contains(r.VendedorPrincipal ?? string.Empty)) return false;
        if (ProdutoresSelecionados.Count > 0)
        {
            var semProdutor = string.IsNullOrWhiteSpace(r.NovoProdutor);
            var corresponde = semProdutor
                ? ProdutoresSelecionados.Contains(SemProdutorDefinido)
                : ProdutoresSelecionados.Contains(r.NovoProdutor!);
            if (!corresponde) return false;
        }

        if (!string.IsNullOrWhiteSpace(FiltroTexto))
        {
            var txt = FiltroTexto.Trim();
            static bool Tem(string? campo, string t) =>
                campo != null && campo.Contains(t, StringComparison.OrdinalIgnoreCase);
            return Tem(r.NomeCliente, txt) || Tem(r.Proposta, txt) || Tem(r.Apolice, txt) ||
                   Tem(r.Placa, txt) || Tem(r.DocumentoPrincipal, txt) || Tem(r.NovoProdutor, txt);
        }
        return true;
    }

    private void AplicarFiltro()
    {
        if (_view == null) return;
        _view.Refresh();
        AtualizarResumo();
    }

    private void AtualizarResumo()
    {
        if (_view == null) { Resumo = string.Empty; return; }
        var itens = _view.Cast<RelatorioRenovacao>().ToList();

        var total = itens.Sum(r => r.PremioLiquido);
        var marcados = itens.Count(r => r.IsChecked);
        Resumo = marcados > 0
            ? $"{itens.Count} registro(s) · {marcados} marcado(s) · Prêmio líquido: {total:C2}"
            : $"{itens.Count} registro(s) · Prêmio líquido: {total:C2}";
        OnPropertyChanged(nameof(TemMarcados));
        OnPropertyChanged(nameof(QuantidadeMarcados));
    }

    [RelayCommand]
    private void LimparFiltros()
    {
        FiltroTexto = string.Empty;
        StatusSelecionados.Clear();
        SeguradorasSelecionadas.Clear();
        RamosSelecionados.Clear();
        VendedoresSelecionados.Clear();
        ProdutoresSelecionados.Clear();
        ProdutoresSelecionados.Add(SemProdutorDefinido);
        MesSelecionado = "Todos";
    }

    // ── Atribuição em massa ────────────────────────────────────────────────────

    [RelayCommand]
    private async Task AtribuirEmMassa()
    {
        var marcados = _todos.Where(r => r.IsChecked).ToList();
        if (marcados.Count == 0) return;

        IsLoading = true;
        try
        {
            foreach (var r in marcados)
                r.NovoProdutor = NovoProdutorEmMassa;

            await _service.SalvarNovoProdutorEmMassaAsync(marcados);

            // Atualiza o filtro de produtores para refletir novas atribuições
            if (!string.IsNullOrEmpty(NovoProdutorEmMassa) && !ProdutoresDisponiveis.Contains(NovoProdutorEmMassa))
                ProdutoresDisponiveis.Add(NovoProdutorEmMassa);

            var produtorAtribuido = NovoProdutorEmMassa;
            foreach (var r in _todos) r.IsChecked = false;
            NovoProdutorEmMassa = string.Empty;

            _view?.Refresh();
            AtualizarResumo();

            MessageBox.Show($"Produtor \"{produtorAtribuido}\" atribuído a {marcados.Count} registro(s).",
                "Atribuição concluída", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erro ao atribuir produtor:\n{ex.Message}", "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task ExcluirMarcados()
    {
        var marcados = _todos.Where(r => r.IsChecked).ToList();
        if (marcados.Count == 0) return;

        var confirmar = MessageBox.Show(
            $"Excluir {marcados.Count} registro(s) importado(s)? Esta ação não pode ser desfeita.",
            "Confirmar exclusão", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirmar != MessageBoxResult.Yes) return;

        IsLoading = true;
        try
        {
            var ids = marcados.Select(r => r.Id).ToList();
            await _service.ExcluirAsync(ids);

            _todos.RemoveAll(r => ids.Contains(r.Id));
            if (_view?.SourceCollection is ObservableCollection<RelatorioRenovacao> fonte)
            {
                foreach (var r in marcados)
                    fonte.Remove(r);
            }
            AtualizarResumo();

            MessageBox.Show($"{marcados.Count} registro(s) excluído(s).",
                "Exclusão concluída", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erro ao excluir registros:\n{ex.Message}", "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── Edição ─────────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task SalvarEdicao(RelatorioRenovacao? reg)
    {
        if (reg == null) return;
        try { await _service.SalvarEdicaoAsync(reg); }
        catch (Exception ex)
        {
            MessageBox.Show($"Erro ao salvar edição:\n{ex.Message}", "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ── Folha Amarela ──────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(TemRegistroSelecionado))]
    private void GerarFolhaAmarela()
    {
        if (RegistroSelecionado == null) return;
        try { _folhaService.GerarEAbrir(RegistroSelecionado); }
        catch (Exception ex)
        {
            MessageBox.Show($"Erro ao gerar folha amarela:\n{ex.Message}", "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task GerarFolhasMarcadas()
    {
        var marcados = ItensVisiveis().Where(r => r.IsChecked).ToList();
        if (marcados.Count == 0)
        {
            MessageBox.Show("Nenhum registro marcado.", "Aviso",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new OpenFolderDialog { Title = "Selecione a pasta de destino para as folhas amarelas" };
        if (dialog.ShowDialog() != true) return;
        var pasta = dialog.FolderName;

        IsLoading = true;
        try
        {
            var ids = marcados.Select(r => r.Id).ToList();
            var anexosPorId = await _anexoService.GetAnexosParaRegistrosAsync(ids);

            var itens = marcados
                .Select(r => (r, anexosPorId.GetValueOrDefault(r.Id, [])))
                .ToList()
                .AsReadOnly();

            var progresso = new Progress<(int Atual, int Total)>(p =>
                Resumo = $"Gerando pasta {p.Atual} de {p.Total}...");

            await _folhaService.GerarLoteAsync(itens, pasta, progresso);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pasta)
                { UseShellExecute = true });

            AtualizarResumo();
            MessageBox.Show($"{marcados.Count} pasta(s) gerada(s) em:\n{pasta}",
                "Concluído", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erro ao gerar:\n{ex.Message}", "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── Anexos ─────────────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(TemRegistroSelecionado))]
    private async Task AnexarArquivos()
    {
        if (RegistroSelecionado == null) return;

        var dialog = new OpenFileDialog
        {
            Title = "Selecionar arquivo(s) para anexar",
            Multiselect = true,
            Filter = "Todos os arquivos|*.*|Imagens|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp|PDF|*.pdf|Word|*.docx;*.doc|Excel|*.xlsx;*.xls"
        };
        if (dialog.ShowDialog() != true) return;

        IsLoading = true;
        int ok = 0, erros = 0;
        foreach (var file in dialog.FileNames)
        {
            try { await _anexoService.AdicionarAsync(RegistroSelecionado.Id, file); ok++; }
            catch { erros++; }
        }
        IsLoading = false;

        var msg = erros == 0
            ? $"{ok} arquivo(s) anexado(s) com sucesso."
            : $"{ok} arquivo(s) anexado(s), {erros} com erro.";
        MessageBox.Show(msg, "Anexar arquivos", MessageBoxButton.OK,
            erros == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    [RelayCommand(CanExecute = nameof(TemRegistroSelecionado))]
    private void AbrirPastaAnexos()
    {
        if (RegistroSelecionado == null) return;
        var pasta = AnexoService.ObterPasta(RegistroSelecionado.Id);
        Directory.CreateDirectory(pasta);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pasta)
            { UseShellExecute = true });
    }

    [RelayCommand(CanExecute = nameof(TemRegistroSelecionado))]
    private void AbrirCadastroCliente()
    {
        if (string.IsNullOrWhiteSpace(RegistroSelecionado?.DocumentoPrincipal)) return;
        WeakReferenceMessenger.Default.Send(new AbrirClienteMessage(RegistroSelecionado.DocumentoPrincipal));
    }

    [RelayCommand(CanExecute = nameof(TemRegistroSelecionado))]
    private void CopiarNomeCliente()
    {
        var nome = RegistroSelecionado?.NomeCliente;
        if (string.IsNullOrWhiteSpace(nome)) return;

        try { System.Windows.Clipboard.SetText(nome); }
        catch (System.Runtime.InteropServices.COMException) { /* área de transferência ocupada */ }
    }

    // ── Seleção em massa ───────────────────────────────────────────────────────

    [RelayCommand]
    private void MarcarTodos()
    {
        foreach (var r in ItensVisiveis()) r.IsChecked = true;
        AtualizarResumo();
    }

    [RelayCommand]
    private void DesmarcarTodos()
    {
        foreach (var r in _todos) r.IsChecked = false;
        AtualizarResumo();
    }

    public void NotificarMarcacao() => AtualizarResumo();

    // ── Helpers ────────────────────────────────────────────────────────────────

    private List<RelatorioRenovacao> ItensVisiveis() =>
        _view?.Cast<RelatorioRenovacao>().ToList() ?? [];

    private bool TemRegistroSelecionado() => RegistroSelecionado != null;

    partial void OnRegistroSelecionadoChanged(RelatorioRenovacao? value)
    {
        GerarFolhaAmarelaCommand.NotifyCanExecuteChanged();
        AnexarArquivosCommand.NotifyCanExecuteChanged();
        AbrirPastaAnexosCommand.NotifyCanExecuteChanged();
        AbrirCadastroClienteCommand.NotifyCanExecuteChanged();
        CopiarNomeClienteCommand.NotifyCanExecuteChanged();
    }
}
