using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace AnalistaPalmaseg.App.ViewModels;

public record FaixaVm(string Faixa, int Quantidade, decimal Total, bool Alerta);

public record LancamentoItemVm(LancamentoBancario L)
{
    public DateTime Data => L.Data;
    public decimal Valor => L.Valor;
    public string Descricao => L.Descricao;
    public SituacaoLancamento Situacao => L.Situacao;
    public string SituacaoTexto => L.Situacao switch
    {
        SituacaoLancamento.Conciliado => L.ConciliadoPor == RecebimentoNfseService.Automatica ? "Conciliado (automático)" : "Conciliado",
        SituacaoLancamento.Ignorado => "Ignorado",
        _ => "Sem nota",
    };
    public string Nota => L.Nota is { } n ? $"NFS-e {n.NumeroNfse} · {n.Tomador?.Nome}" : "—";
}

/// <summary>Notas fiscais › Recebimentos: o que falta receber e a conciliação com o extrato bancário (OFX).</summary>
public partial class RecebimentosNfseViewModel(
    RecebimentoNfseService recebimentoService,
    EmissorNfseService emissorService,
    NotaFiscalService notaService,
    SessaoService sessao) : ObservableObject
{
    /// <summary>Abre a nota na tela Notas (definido pelo MainViewModel).</summary>
    public Func<int, Task>? AbrirNota { get; set; }

    public ObservableCollection<KeyValuePair<int?, string>> Emissores { get; } = [];
    [ObservableProperty] private int? _emissorId;
    [ObservableProperty] private bool _isLoading;

    // ── A receber ──
    public ObservableCollection<LinhaPendencia> Pendencias { get; } = [];
    public ObservableCollection<FaixaVm> Faixas { get; } = [];
    [ObservableProperty] private LinhaPendencia? _pendenciaSelecionada;
    [ObservableProperty] private string _tomador = string.Empty;
    [ObservableProperty] private DateTime? _autorizadasAte;
    [ObservableProperty] private string _resumoPendencias = string.Empty;

    // ── Extrato ──
    public IReadOnlyList<KeyValuePair<SituacaoLancamento?, string>> Situacoes { get; } =
    [
        new(SituacaoLancamento.Pendente, "Sem nota"),
        new(SituacaoLancamento.Conciliado, "Conciliados"),
        new(SituacaoLancamento.Ignorado, "Ignorados"),
        new(null, "Todos"),
    ];
    public ObservableCollection<LancamentoItemVm> Lancamentos { get; } = [];
    public ObservableCollection<SugestaoConciliacao> Sugestoes { get; } = [];
    [ObservableProperty] private SituacaoLancamento? _situacao = SituacaoLancamento.Pendente;
    [ObservableProperty] private LancamentoItemVm? _lancamentoSelecionado;
    [ObservableProperty] private SugestaoConciliacao? _sugestaoSelecionada;
    [ObservableProperty] private string _resumoExtrato = string.Empty;
    [ObservableProperty] private string? _resultadoImportacao;

    public bool PodeOperar => EmissorId is { } id && sessao.Nfse.Pode(id, AcaoNfse.Emitir);

    public async Task CarregarAsync()
    {
        try
        {
            IsLoading = true;
            var emissores = sessao.Nfse.Filtrar(await emissorService.GetTodosAsync(), AcaoNfse.Ver);
            var atual = EmissorId;
            Emissores.Clear();
            foreach (var e in emissores) Emissores.Add(new(e.Id, e.RazaoSocial));
            EmissorId = Emissores.Any(e => e.Key == atual) ? atual : Emissores.FirstOrDefault().Key;
            await AtualizarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally { IsLoading = false; }
    }

    partial void OnEmissorIdChanged(int? value)
    {
        OnPropertyChanged(nameof(PodeOperar));
        ResultadoImportacao = null;
        _ = AtualizarAsync();
    }

    partial void OnSituacaoChanged(SituacaoLancamento? value) => _ = CarregarLancamentosAsync();

    private async Task AtualizarAsync()
    {
        await BuscarPendenciasAsync();
        await CarregarLancamentosAsync();
    }

    // ── A receber ──

    [RelayCommand]
    private async Task BuscarPendenciasAsync()
    {
        if (EmissorId is null) { Pendencias.Clear(); Faixas.Clear(); return; }
        try
        {
            var linhas = await recebimentoService.PendenciasAsync(new FiltroPendencias(EmissorId, AutorizadasAte, Tomador));
            Pendencias.Clear();
            foreach (var l in linhas.OrderByDescending(l => l.DiasEmAberto)) Pendencias.Add(l);
            var resumo = RecebimentoNfseService.Resumir(linhas);
            Faixas.Clear();
            foreach (var (faixa, qtde, total) in resumo.PorFaixa)
                Faixas.Add(new FaixaVm(faixa, qtde, total, faixa is "61 a 90 dias" or "Mais de 90 dias" && qtde > 0));
            ResumoPendencias = linhas.Count == 0 ? "Nenhuma nota autorizada esperando recebimento."
                : $"{linhas.Count} nota(s) a receber · {Auditoria.Moeda(resumo.Total)}";
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task MarcarRecebidaAsync()
    {
        if (PendenciaSelecionada is not { } p) { NotaAcoes.Aviso("Selecione uma nota na lista."); return; }
        try
        {
            var nota = await notaService.GetAsync(p.NotaId) ?? throw new InvalidOperationException("Nota não encontrada.");
            sessao.Nfse.Exigir(nota.EmissorId, AcaoNfse.Emitir);
            if (await NotaAcoes.MarcarRecebidaAsync(recebimentoService, nota, sessao.NomeUsuario)) await BuscarPendenciasAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task AbrirNotaAsync()
    {
        var id = PendenciaSelecionada?.NotaId ?? LancamentoSelecionado?.L.NotaId;
        if (id is not null && AbrirNota is not null) await AbrirNota(id.Value);
    }

    // ── Extrato ──

    [RelayCommand]
    private async Task ImportarOfxAsync()
    {
        if (EmissorId is not { } emissorId) { NotaAcoes.Aviso("Escolha o CNPJ dono da conta."); return; }
        var dlg = new OpenFileDialog
        {
            Title = "Extrato bancário (OFX) da conta deste CNPJ",
            Filter = "Extrato OFX (*.ofx)|*.ofx|Todos os arquivos (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            sessao.Nfse.Exigir(emissorId, AcaoNfse.Emitir);
            IsLoading = true;
            var mensagens = new List<string>();
            foreach (var arquivo in dlg.FileNames)
            {
                try
                {
                    var r = await recebimentoService.ImportarOfxAsync(emissorId, arquivo, await File.ReadAllBytesAsync(arquivo), sessao.NomeUsuario);
                    mensagens.Add($"{Path.GetFileName(arquivo)}: {r.Lidos} lançamento(s), {r.Novos} crédito(s) novo(s)" +
                                  (r.JaImportados > 0 ? $", {r.JaImportados} já importado(s)" : "") +
                                  $" · {r.Conciliados} conciliado(s) automaticamente · {r.Pendentes} sem nota.");
                }
                catch (InvalidOperationException ex) { mensagens.Add($"{Path.GetFileName(arquivo)}: {ex.Message}"); }
            }
            ResultadoImportacao = string.Join(Environment.NewLine, mensagens);
            Situacao = SituacaoLancamento.Pendente;
            await AtualizarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task CarregarLancamentosAsync()
    {
        if (EmissorId is not { } emissorId) { Lancamentos.Clear(); return; }
        try
        {
            var lista = await recebimentoService.GetLancamentosAsync(emissorId, Situacao, null, null);
            Lancamentos.Clear();
            foreach (var l in lista) Lancamentos.Add(new LancamentoItemVm(l));
            var todos = Situacao is null ? lista : await recebimentoService.GetLancamentosAsync(emissorId, null, null, null);
            ResumoExtrato = todos.Count == 0 ? "Nenhum extrato importado para este CNPJ."
                : $"{todos.Count} crédito(s) importado(s) · {todos.Count(l => l.Situacao == SituacaoLancamento.Conciliado)} conciliado(s) · " +
                  $"{todos.Count(l => l.Situacao == SituacaoLancamento.Pendente)} sem nota ({Auditoria.Moeda(todos.Where(l => l.Situacao == SituacaoLancamento.Pendente).Sum(l => l.Valor))})";
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    partial void OnLancamentoSelecionadoChanged(LancamentoItemVm? value)
    {
        Sugestoes.Clear();
        if (value is { Situacao: SituacaoLancamento.Pendente }) _ = CarregarSugestoesAsync(value.L.Id);
    }

    private async Task CarregarSugestoesAsync(long id)
    {
        try
        {
            var lista = await recebimentoService.SugestoesAsync(id);
            if (LancamentoSelecionado?.L.Id != id) return;
            Sugestoes.Clear();
            foreach (var s in lista) Sugestoes.Add(s);
            SugestaoSelecionada = Sugestoes.FirstOrDefault();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task VincularAsync()
    {
        if (LancamentoSelecionado is not { } l || SugestaoSelecionada is not { } s) return;
        try
        {
            sessao.Nfse.Exigir(l.L.EmissorId, AcaoNfse.Emitir);
            if (s.Nota.ValorLiquido != l.Valor && MessageBox.Show(
                    $"O crédito é de {Auditoria.Moeda(l.Valor)} e a nota tem líquido de {Auditoria.Moeda(s.Nota.ValorLiquido)}. Vincular mesmo assim?",
                    "Valores diferentes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            await recebimentoService.VincularAsync(l.L.Id, s.Nota.Id, sessao.NomeUsuario);
            await AtualizarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task IgnorarAsync()
    {
        if (LancamentoSelecionado is not { } l) return;
        try
        {
            sessao.Nfse.Exigir(l.L.EmissorId, AcaoNfse.Emitir);
            await recebimentoService.IgnorarAsync(l.L.Id, l.Situacao != SituacaoLancamento.Ignorado, sessao.NomeUsuario);
            await CarregarLancamentosAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task ConciliarNovamenteAsync()
    {
        if (EmissorId is not { } emissorId) return;
        try
        {
            sessao.Nfse.Exigir(emissorId, AcaoNfse.Emitir);
            var n = await recebimentoService.ConciliarAutomaticoAsync(emissorId, sessao.NomeUsuario);
            ResultadoImportacao = n == 0 ? "Nenhum novo casamento automático (notas emitidas depois do extrato entram aqui)."
                : $"{n} lançamento(s) conciliado(s) automaticamente.";
            await AtualizarAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }
}
