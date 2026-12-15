using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;

namespace AnalistaPalmaseg.App.ViewModels;

public enum TipoOrigem { SeguroNovo, RenPalma }

public partial class ItemControleBoleto : ObservableObject
{
    public int Id { get; init; }
    public TipoOrigem Tipo { get; init; }
    public string Segurado { get; init; } = string.Empty;
    public string Seguradora { get; init; } = string.Empty;
    public DateTime? Vigencia { get; init; }
    public string Produtor { get; init; } = string.Empty;
    public int Parcelas { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progresso), nameof(Completo))]
    private int _boletosGerados;

    public string Progresso => $"{BoletosGerados}/{Parcelas}";
    public bool Completo => Parcelas > 0 && BoletosGerados >= Parcelas;
    [ObservableProperty]
    private string _observacao = string.Empty;

    public string TipoLabel => Tipo == TipoOrigem.SeguroNovo ? "NOVO" : "RENOV.";
}

public partial class ControleBoletosViewModel : ObservableObject
{
    private readonly SeguroNovoService _seguroNovoService;
    private readonly RelatorioRenovacaoService _renovacaoService;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _apenasPendentes;
    [ObservableProperty] private string _produtorSelecionado = TodosProdutores;
    [ObservableProperty] private string _buscaCliente = string.Empty;
    [ObservableProperty] private ItemControleBoleto? _itemSelecionado;

    public const string TodosProdutores = "Todos os produtores";
    public ObservableCollection<string> Produtores { get; } = [TodosProdutores];

    public ObservableCollection<ItemControleBoleto> Itens { get; } = [];
    public ObservableCollection<ItemControleBoleto> ItensFiltrados { get; } = [];

    public ControleBoletosViewModel(
        SeguroNovoService seguroNovoService,
        RelatorioRenovacaoService renovacaoService)
    {
        _seguroNovoService = seguroNovoService;
        _renovacaoService = renovacaoService;
    }

    [RelayCommand]
    public async Task CarregarAsync()
    {
        IsLoading = true;
        try
        {
            Itens.Clear();

            var segurosNovos = await _seguroNovoService.GetTodosAsync();
            foreach (var s in segurosNovos)
            {
                if (!s.FormaPagamento.Contains("boleto", StringComparison.OrdinalIgnoreCase)) continue;
                var parcelas = s.Parcelas ?? 1;
                if (parcelas < 1) parcelas = 1;
                Itens.Add(new ItemControleBoleto
                {
                    Id         = s.Id,
                    Tipo       = TipoOrigem.SeguroNovo,
                    Segurado   = s.Segurado,
                    Seguradora = s.Cia,
                    Vigencia   = s.Vigencia,
                    Produtor   = s.CriadoPor ?? string.Empty,
                    Parcelas   = parcelas,
                    BoletosGerados = s.BoletosGerados,
                    Observacao = s.ObservacaoBoletos ?? string.Empty,
                });
            }

            var renovacoes = await _renovacaoService.GetRenPalmaAsync();
            foreach (var r in renovacoes)
            {
                var forma = r.FechamentoFormaPagamento ?? string.Empty;
                if (!forma.Contains("boleto", StringComparison.OrdinalIgnoreCase)) continue;
                var parcelas = ParseParcelas(r.FechamentoParcelamento) ?? r.NumeroParcelas;
                if (parcelas < 1) parcelas = 1;
                Itens.Add(new ItemControleBoleto
                {
                    Id         = r.Id,
                    Tipo       = TipoOrigem.RenPalma,
                    Segurado   = r.NomeCliente ?? string.Empty,
                    Seguradora = r.FechamentoSeguradora ?? r.Seguradora ?? string.Empty,
                    Vigencia   = r.VigenciaFinal,
                    Produtor   = r.NovoProdutor ?? string.Empty,
                    Parcelas   = parcelas,
                    BoletosGerados = r.BoletosGerados,
                    Observacao = r.ObservacaoBoletos ?? string.Empty,
                });
            }

            var atual = ProdutorSelecionado;
            Produtores.Clear();
            Produtores.Add(TodosProdutores);
            foreach (var p in Itens.Select(i => i.Produtor).Where(p => !string.IsNullOrWhiteSpace(p))
                         .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p))
                Produtores.Add(p);
            ProdutorSelecionado = Produtores.Contains(atual) ? atual : TodosProdutores;

            AplicarFiltro();
        }
        finally
        {
            IsLoading = false;
        }
    }

    partial void OnApenasPendentesChanged(bool _) => AplicarFiltro();
    partial void OnProdutorSelecionadoChanged(string _) => AplicarFiltro();
    partial void OnBuscaClienteChanged(string _) => AplicarFiltro();

    private void AplicarFiltro()
    {
        ItensFiltrados.Clear();
        var fonte = ApenasPendentes ? Itens.Where(i => !i.Completo) : Itens.AsEnumerable();
        if (!string.IsNullOrEmpty(ProdutorSelecionado) && ProdutorSelecionado != TodosProdutores)
            fonte = fonte.Where(i => string.Equals(i.Produtor, ProdutorSelecionado, StringComparison.OrdinalIgnoreCase));
        var busca = BuscaCliente?.Trim();
        if (!string.IsNullOrEmpty(busca))
            fonte = fonte.Where(i => i.Segurado.Contains(busca, StringComparison.OrdinalIgnoreCase));
        foreach (var item in fonte.OrderBy(i => i.Vigencia))
            ItensFiltrados.Add(item);
    }

    [RelayCommand]
    private async Task IncrementarBoleto(ItemControleBoleto? item)
    {
        if (item == null || item.BoletosGerados >= item.Parcelas) return;
        item.BoletosGerados++;
        await SalvarAsync(item);
        if (ApenasPendentes && item.Completo)
            ItensFiltrados.Remove(item);
    }

    [RelayCommand]
    private async Task DecrementarBoleto(ItemControleBoleto? item)
    {
        if (item == null || item.BoletosGerados <= 0) return;
        item.BoletosGerados--;
        await SalvarAsync(item);
    }

    private async Task SalvarAsync(ItemControleBoleto item)
    {
        try
        {
            if (item.Tipo == TipoOrigem.SeguroNovo)
                await _seguroNovoService.SalvarBoletosGeradosAsync(item.Id, item.BoletosGerados);
            else
                await _renovacaoService.SalvarBoletosGeradosAsync(item.Id, item.BoletosGerados);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erro ao salvar:\n{ex.Message}", "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task SalvarObservacao(ItemControleBoleto? item)
    {
        if (item == null) return;
        try
        {
            var texto = string.IsNullOrWhiteSpace(item.Observacao) ? null : item.Observacao.Trim();
            if (item.Tipo == TipoOrigem.SeguroNovo)
                await _seguroNovoService.SalvarObservacaoBoletosAsync(item.Id, texto);
            else
                await _renovacaoService.SalvarObservacaoBoletosAsync(item.Id, texto);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erro ao salvar observação:\n{ex.Message}", "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ── Abrir um boleto vindo de outra tela (ex.: Dashboard de Emissão) ─────
    public async Task AbrirItemAsync(TipoOrigem tipo, int id)
    {
        await CarregarAsync();
        var item = Itens.FirstOrDefault(i => i.Tipo == tipo && i.Id == id);
        if (item == null) return;

        if (!ItensFiltrados.Contains(item))
        {
            // Limpa filtros que escondem o item
            ApenasPendentes = false;
            ProdutorSelecionado = TodosProdutores;
            BuscaCliente = string.Empty;
        }
        ItemSelecionado = item;
    }

    // ── Anexos (mesmas pastas usadas no Dashboard de Emissão) ───────────────
    [RelayCommand]
    private void AbrirPastaAnexos()
    {
        var item = ItemSelecionado;
        if (item == null) return;
        var pasta = item.Tipo == TipoOrigem.SeguroNovo
            ? AnexoService.ObterPastaSeguroNovo(item.Id)
            : AnexoService.ObterPasta(item.Id);
        AnexoService.AbrirPastaNoExplorer(pasta);
    }

    private static int? ParseParcelas(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var digits = new string(texto.Where(char.IsDigit).ToArray());
        if (string.IsNullOrEmpty(digits)) return 1; // "À Vista", "avista", etc. → 1 boleto
        return int.TryParse(digits, out var n) && n > 0 ? n : 1;
    }
}
