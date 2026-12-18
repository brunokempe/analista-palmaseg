using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using AnalistaPalmaseg.Core.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Linha do extrato na revisão (seleção e correções).</summary>
public partial class ItemExtratoVm : ObservableObject
{
    private readonly Action _aoMudar;

    public ItemExtratoVm(ItemExtrato item, Action aoMudar)
    {
        Item = item;
        _aoMudar = aoMudar;
        _selecionado = item.Selecionado;
        _segurado = item.Segurado;
        _documento = DocumentoFiscal.Formatar(item.DocumentoSegurado);
        _valor = item.ValorComissao;
    }

    public ItemExtrato Item { get; }
    public int Ordem => Item.Ordem;
    public string? Apolice => Item.NumeroApolice;
    public string? Endosso => Item.Endosso;
    public string? Parcela => Item.Parcela;
    public string? Ramo => Item.Ramo;
    public decimal? Premio => Item.Premio;
    public decimal? Percentual => Item.PercentualComissao;
    public string Vinculo => Item.Vinculo ?? "—";
    public bool Emitida => Item.NotaId is not null;
    public bool Editavel => !Emitida;
    public string NotaTexto => Item.Nota is { } n
        ? (n.NumeroNfse is { } num ? $"NFS-e {num}" : NotaAcoes.TextoStatus(n))
        : "";

    [ObservableProperty] private bool _selecionado;
    [ObservableProperty] private string _segurado;
    [ObservableProperty] private string _documento;
    [ObservableProperty] private decimal _valor;

    partial void OnSelecionadoChanged(bool value) => _aoMudar();
    partial void OnValorChanged(decimal value) => _aoMudar();
    partial void OnDocumentoChanged(string value) => _aoMudar();

    public EdicaoItemExtrato ParaEdicao() => new(Item.Id, Selecionado, Segurado, Documento, Valor);
}

/// <summary>Notas Fiscais › Importar extrato: lê o PDF com IA, revisa e emite em lote.</summary>
public partial class ImportarExtratoViewModel(
    EmissorNfseService emissorService,
    CadastroNfseService cadastroService,
    ImportacaoExtratoService importacaoService,
    SessaoService sessao) : ObservableObject
{
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _progresso;

    /// <summary>Abre a nota na tela de Notas (ligado pelo MainViewModel).</summary>
    public Func<int, Task>? AbrirNota { get; set; }

    public ObservableCollection<EmissorNfse> Emissores { get; } = [];
    public ObservableCollection<ResumoImportacaoExtrato> Historico { get; } = [];
    public ObservableCollection<Seguradora> Seguradoras { get; } = [];
    public ObservableCollection<ServicoNfse> Servicos { get; } = [];
    public ObservableCollection<ItemExtratoVm> Itens { get; } = [];

    public IReadOnlyList<KeyValuePair<ModoEmissaoExtrato, string>> Modos { get; } =
    [
        new(ModoEmissaoExtrato.AgrupadaNaSeguradora, "Uma nota para a seguradora (soma das linhas)"),
        new(ModoEmissaoExtrato.UmaPorSegurado, "Uma nota por segurado (tomador = segurado)"),
    ];

    [ObservableProperty] private EmissorNfse? _emissorSelecionado;
    [ObservableProperty] private DateTime _competenciaImportacao = DateTime.Today;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TemImportacao))]
    private ResumoImportacaoExtrato? _historicoSelecionado;

    // Revisão
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TemImportacao), nameof(EmRevisao), nameof(Conferencia), nameof(ConferenciaOk), nameof(Avisos))]
    private ImportacaoExtrato? _importacao;

    [ObservableProperty] private int? _seguradoraId;
    [ObservableProperty] private ModoEmissaoExtrato _modo = ModoEmissaoExtrato.AgrupadaNaSeguradora;
    [ObservableProperty] private ServicoNfse? _servicoSelecionado;
    [ObservableProperty] private DateTime _competencia = DateTime.Today;
    [ObservableProperty] private string? _rodape;

    [ObservableProperty] private string _resumoSelecao = string.Empty;
    [ObservableProperty] private string _textoEmitir = "EMITIR";

    public bool TemImportacao => Importacao is not null;
    public bool EmRevisao => Importacao?.Status == StatusImportacaoExtrato.EmRevisao;
    public bool ConferenciaOk => Importacao?.TotalConfere != false;
    public string? Avisos => Importacao?.AvisosLeitura;

    public string Conferencia => Importacao switch
    {
        null => "",
        { TotalImpresso: null } i => $"O extrato não imprime total. Soma das linhas lidas: {i.TotalLido:C2}.",
        { TotalConfere: true } i => $"Total confere: impresso {i.TotalImpresso:C2} = soma das linhas {i.TotalLido:C2}.",
        var i => $"Total NÃO confere: impresso {i.TotalImpresso:C2} × soma das linhas {i.TotalLido:C2} " +
                 $"(diferença {i.TotalImpresso - i.TotalLido:C2}). Confira as linhas com o PDF antes de emitir.",
    };

    // ── Carga ─────────────────────────────────────────────────────────

    public async Task CarregarAsync()
    {
        IsLoading = true;
        try
        {
            var atual = EmissorSelecionado?.Id;
            Emissores.Clear();
            foreach (var e in sessao.Nfse.Filtrar(await emissorService.GetTodosAsync(somenteAtivos: true), AcaoNfse.Emitir))
                Emissores.Add(e);
            EmissorSelecionado = Emissores.FirstOrDefault(e => e.Id == atual) ?? Emissores.FirstOrDefault();

            var seguradoras = await importacaoService.GetSeguradorasAsync();
            Seguradoras.Clear();
            foreach (var s in seguradoras) Seguradoras.Add(s);
            if (EmissorSelecionado?.Id == atual) await CarregarHistoricoAsync(); // senão a troca de emissor já recarrega
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally { IsLoading = false; }
    }

    partial void OnEmissorSelecionadoChanged(EmissorNfse? value) => _ = CarregarEmissorAsync();

    private async Task CarregarEmissorAsync()
    {
        // Lê primeiro e troca a lista de uma vez: duas cargas ao mesmo tempo não duplicam itens.
        var servicos = EmissorSelecionado is null ? [] : await cadastroService.GetServicosAsync(EmissorSelecionado.Id, somenteAtivos: true);
        Servicos.Clear();
        foreach (var s in servicos) Servicos.Add(s);
        ServicoSelecionado = Servicos.FirstOrDefault();
        await CarregarHistoricoAsync();
    }

    private async Task CarregarHistoricoAsync()
    {
        var sel = HistoricoSelecionado?.Id ?? Importacao?.Id;
        var lista = EmissorSelecionado is null && !sessao.Nfse.IsAdmin
            ? []
            : await importacaoService.GetHistoricoAsync(EmissorSelecionado?.Id);
        Historico.Clear();
        foreach (var h in lista) Historico.Add(h);
        HistoricoSelecionado = Historico.FirstOrDefault(h => h.Id == sel);
    }

    partial void OnHistoricoSelecionadoChanged(ResumoImportacaoExtrato? value)
    {
        if (value is null) return;
        _ = AbrirAsync(value.Id);
    }

    private async Task AbrirAsync(int id)
    {
        try
        {
            var imp = await importacaoService.GetAsync(id);
            Itens.Clear();
            if (imp is null) { Importacao = null; return; }
            foreach (var i in imp.Itens) Itens.Add(new ItemExtratoVm(i, AtualizarResumo));
            SeguradoraId = imp.SeguradoraId;
            Modo = imp.Modo;
            Competencia = imp.Competencia;
            Rodape = imp.Rodape;
            Importacao = imp;
            AtualizarResumo();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    partial void OnModoChanged(ModoEmissaoExtrato value) => AtualizarResumo();

    private void AtualizarResumo()
    {
        var sel = Itens.Where(i => i.Selecionado && !i.Emitida).ToList();
        var total = sel.Sum(i => i.Valor);
        ResumoSelecao = $"{Itens.Count(i => i.Selecionado)} de {Itens.Count} linha(s) selecionada(s) · " +
                        $"a emitir: {sel.Count} linha(s), {total:C2}" +
                        (Itens.Any(i => i.Emitida) ? $" · {Itens.Count(i => i.Emitida)} já com nota" : "");
        TextoEmitir = sel.Count == 0
            ? "NADA A EMITIR"
            : Modo == ModoEmissaoExtrato.AgrupadaNaSeguradora
                ? $"EMITIR 1 NOTA ({total:C2})"
                : $"EMITIR {sel.Count(i => i.Valor > 0)} NOTA(S)";
    }

    // ── Importar ──────────────────────────────────────────────────────

    [RelayCommand]
    private async Task ImportarAsync()
    {
        if (EmissorSelecionado is null)
        {
            NotaAcoes.Aviso("Escolha o emissor.");
            return;
        }
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Extrato de comissão (PDF)",
            Filter = "PDF (*.pdf)|*.pdf",
        };
        if (dlg.ShowDialog() != true) return;

        try { sessao.Nfse.Exigir(EmissorSelecionado.Id, AcaoNfse.Emitir); }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); return; }
        IsLoading = true;
        Progresso = "Lendo o extrato com IA. Pode levar até alguns minutos em extratos grandes…";
        try
        {
            var pdf = await File.ReadAllBytesAsync(dlg.FileName);
            var imp = await importacaoService.ImportarAsync(EmissorSelecionado.Id, pdf, dlg.FileName, CompetenciaImportacao,
                sessao.NomeUsuario);
            await CarregarHistoricoAsync();
            HistoricoSelecionado = Historico.FirstOrDefault(h => h.Id == imp.Id);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally
        {
            Progresso = null;
            IsLoading = false;
        }
    }

    // ── Revisão e emissão ─────────────────────────────────────────────

    private Task SalvarInternoAsync() =>
        importacaoService.SalvarRevisaoAsync(Importacao!.Id, SeguradoraId, Competencia, Modo, Rodape,
            Itens.Where(i => i.Editavel).Select(i => i.ParaEdicao()).ToList());

    [RelayCommand]
    private async Task SalvarRevisaoAsync()
    {
        if (Importacao is null || !EmRevisao) return;
        try
        {
            await SalvarInternoAsync();
            await RecarregarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task EmitirAsync()
    {
        if (Importacao is null || !EmRevisao) return;
        if (ServicoSelecionado is null)
        {
            NotaAcoes.Aviso("Escolha o serviço.");
            return;
        }
        var confirmacao = (Importacao.TotalConfere == false
                              ? "ATENÇÃO: o total impresso no extrato não confere com a soma das linhas.\n\n"
                              : "") +
                          $"{TextoEmitir.Replace("EMITIR", "Emitir").ToLowerInvariant()}?\n\n{ResumoSelecao}";
        if (EmissorSelecionado?.Ambiente == AmbienteNfse.Producao)
            confirmacao += "\n\nAmbiente de PRODUÇÃO: as notas têm valor fiscal.";
        if (MessageBox.Show(char.ToUpper(confirmacao[0]) + confirmacao[1..], "Emitir notas do extrato",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsLoading = true;
        try
        {
            sessao.Nfse.Exigir(Importacao.EmissorId, AcaoNfse.Emitir);
            await SalvarInternoAsync();
            var r = await importacaoService.EmitirAsync(Importacao.Id, ServicoSelecionado.Id, sessao.NomeUsuario);
            var msg = $"{r.NotasEnfileiradas} nota(s) enviada(s) para a fila. Acompanhe em Notas fiscais › Notas.";
            if (r.Problemas.Count > 0) msg += "\n\nFicaram de fora:\n• " + string.Join("\n• ", r.Problemas);
            MessageBox.Show(msg, "Emitir notas do extrato", MessageBoxButton.OK,
                r.Problemas.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            await RecarregarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task DescartarAsync()
    {
        if (Importacao is null || !EmRevisao) return;
        if (MessageBox.Show($"Descartar a importação de {Importacao.NomeArquivo}? Ela fica no histórico como descartada.",
                "Descartar importação", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            await importacaoService.DescartarAsync(Importacao.Id, sessao.NomeUsuario);
            await RecarregarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task AbrirPdfAsync()
    {
        if (Importacao is null) return;
        try
        {
            var pdf = await importacaoService.ObterPdfAsync(Importacao.Id);
            if (pdf is null) return;
            var caminho = Path.Combine(Path.GetTempPath(), $"extrato-{Importacao.Id}.pdf");
            await File.WriteAllBytesAsync(caminho, pdf);
            Process.Start(new ProcessStartInfo(caminho) { UseShellExecute = true });
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task VerNotaAsync(ItemExtratoVm? item)
    {
        if (item?.Item.NotaId is { } id && AbrirNota is not null) await AbrirNota(id);
    }

    [RelayCommand]
    private void MarcarTodas()
    {
        foreach (var i in Itens.Where(i => i.Editavel)) i.Selecionado = true;
    }

    [RelayCommand]
    private void DesmarcarTodas()
    {
        foreach (var i in Itens.Where(i => i.Editavel)) i.Selecionado = false;
    }

    private async Task RecarregarAsync()
    {
        var id = Importacao?.Id;
        await CarregarHistoricoAsync();
        if (id is { } i) await AbrirAsync(i);
    }
}
