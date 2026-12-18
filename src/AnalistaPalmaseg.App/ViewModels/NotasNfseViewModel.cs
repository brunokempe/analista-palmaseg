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
    AuditoriaNfseService auditoriaService,
    PacoteContadorService pacoteService,
    RecebimentoNfseService recebimentoService,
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
    /// <summary>Quem fez o quê nesta nota (auditoria).</summary>
    public ObservableCollection<LinhaAuditoria> Historico { get; } = [];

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
        nameof(TemDocumentos), nameof(StatusDetalhe), nameof(MensagemDetalhe), nameof(DicaDetalhe), nameof(CausaDetalhe), nameof(CasosDetalhe),
        nameof(Substituicao), nameof(PodeMarcarRecebida), nameof(PodeDesfazerRecebimento), nameof(RecebimentoTexto), nameof(MostraRecebimento))]
    private NotaFiscalServico? _detalhe;

    [ObservableProperty] private NotaItemVm? _notaSelecionada;

    public bool TemDetalhe => Detalhe is not null;
    public bool PodeCancelar => Detalhe is { Status: StatusNota.Autorizada } d && sessao.Nfse.Pode(d.EmissorId, AcaoNfse.Cancelar);
    public bool PodeSubstituir => PodeCancelar;
    public bool PodeMarcarRecebida => Detalhe is { Status: StatusNota.Autorizada, RecebidoEm: null } d && sessao.Nfse.Pode(d.EmissorId, AcaoNfse.Emitir);
    public bool PodeDesfazerRecebimento => Detalhe is { RecebidoEm: not null } d && sessao.Nfse.Pode(d.EmissorId, AcaoNfse.Emitir);
    public bool MostraRecebimento => Detalhe is { Status: StatusNota.Autorizada } or { RecebidoEm: not null };
    public string RecebimentoTexto => Detalhe switch
    {
        { RecebidoEm: { } r } d => $"Recebida em {r:dd/MM/yyyy} · {Auditoria.Moeda(d.ValorRecebido ?? 0)} · " +
            (d.RecebimentoOrigem != RecebimentoNfseService.OrigemOfx ? $"marcada à mão{(d.RecebimentoPor is null ? "" : " por " + d.RecebimentoPor)}"
                : d.RecebimentoPor == RecebimentoNfseService.Automatica ? "conciliada automaticamente pelo extrato"
                : $"extrato bancário{(d.RecebimentoPor is null ? "" : ", vinculada por " + d.RecebimentoPor)}") +
            (d.ValorRecebido is { } v && v != d.ValorLiquido ? $" · diferença {Auditoria.Moeda(v - d.ValorLiquido)}" : ""),
        { Status: StatusNota.Autorizada, DataAutorizacao: { } a } => $"A receber há {(DateTime.Today - a.Date).Days} dia(s)",
        _ => "",
    };
    public bool PodeCorrigir => Detalhe is { Status: StatusNota.Rejeitada or StatusNota.Erro } d && sessao.Nfse.Pode(d.EmissorId, AcaoNfse.Emitir);
    public bool TemDocumentos => Detalhe?.ChaveAcesso is not null;
    public string StatusDetalhe => Detalhe is null ? "" : NotaAcoes.TextoStatus(Detalhe);

    private ExplicacaoRejeicao? Explicacao => Detalhe is { Status: StatusNota.Rejeitada or StatusNota.Erro or StatusNota.NaFila, MensagemRejeicao: not null } d
        ? MensagensSefin.Explicar(d.CodigoRejeicao, d.MensagemRejeicao)
        : null;
    public string? MensagemDetalhe => Explicacao?.Mensagem ?? Detalhe?.Alertas;
    public string? DicaDetalhe => Explicacao?.Dica;
    public string? CausaDetalhe => Explicacao?.Conhecida is { } k ? "Causa: " + k.Causa : null;

    /// <summary>Casos anteriores da mesma rejeição na base de conhecimento (mais recentes primeiro).</summary>
    public string? CasosDetalhe => Explicacao?.Conhecida is { Casos.Count: > 0 } k
        ? "Já aconteceu:" + string.Concat(k.Casos.OrderByDescending(c => c.Data).Take(3).Select(c =>
            $"\n• {DataCaso(c.Data)}{(c.Ambiente is null ? "" : $" ({c.Ambiente})")}: {c.Contexto} → {c.Solucao}"))
        : null;

    private static string DataCaso(string d) =>
        DateTime.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var x)
            ? x.ToString("dd/MM/yyyy") : d;

    public string? Substituicao => Detalhe?.NotaSubstituidaId is { } id
        ? $"Substitui a nota #{id} (motivo {Detalhe.CodigoMotivoSubstituicao}{(string.IsNullOrEmpty(Detalhe.MotivoSubstituicao) ? "" : ": " + Detalhe.MotivoSubstituicao)})"
        : null;

    // ── Carga ─────────────────────────────────────────────────────────

    public async Task CarregarAsync()
    {
        if (Emissores.Count == 0)
        {
            // Quem só tem acesso a alguns CNPJs escolhe um de cada vez (não há "Todos").
            if (sessao.Nfse.VeTodos) Emissores.Add(new(null, "Todos os emissores"));
            foreach (var e in sessao.Nfse.Filtrar(await emissorService.GetTodosAsync(somenteAtivos: false), AcaoNfse.Ver))
                Emissores.Add(new(e.Id, e.RazaoSocial));
            EmissorId ??= sessao.Nfse.VeTodos ? null : Emissores.FirstOrDefault().Key;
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
        if (!sessao.Nfse.VeTodos && (EmissorId is not { } e || !sessao.Nfse.Pode(e, AcaoNfse.Ver)))
        {
            Notas.Clear();
            Detalhe = null;
            Resumo = Emissores.Count == 0 ? "Você não tem acesso às notas de nenhum CNPJ." : "Escolha o emissor.";
            return;
        }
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
        EmissorId = sessao.Nfse.VeTodos ? null : Emissores.FirstOrDefault().Key;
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
            if (nota is not null && !sessao.Nfse.Pode(nota.EmissorId, AcaoNfse.Ver)) nota = null;
            Eventos.Clear();
            Historico.Clear();
            if (nota is not null)
                foreach (var h in await auditoriaService.BuscarAsync(new FiltroAuditoria(NotaId: nota.Id, Limite: 50)))
                    Historico.Add(h);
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
    private async Task MarcarRecebidaAsync()
    {
        if (Detalhe is null) return;
        try
        {
            sessao.Nfse.Exigir(Detalhe.EmissorId, AcaoNfse.Emitir);
            if (await NotaAcoes.MarcarRecebidaAsync(recebimentoService, Detalhe, sessao.NomeUsuario))
                await CarregarDetalheAsync(Detalhe.Id);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task DesfazerRecebimentoAsync()
    {
        if (Detalhe is null) return;
        if (System.Windows.MessageBox.Show($"Voltar a NFS-e {Detalhe.NumeroNfse} para \"a receber\"? Se veio do extrato, o lançamento volta para pendente.",
                "Desfazer recebimento", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes)
            return;
        try
        {
            sessao.Nfse.Exigir(Detalhe.EmissorId, AcaoNfse.Emitir);
            await recebimentoService.DesfazerAsync(Detalhe.Id, sessao.NomeUsuario);
            await CarregarDetalheAsync(Detalhe.Id);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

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
            sessao.Nfse.Exigir(Detalhe.EmissorId, AcaoNfse.Cancelar);
            if (await NotaAcoes.CancelarAsync(notaService, Detalhe, sessao.NomeUsuario)) await BuscarAsync();
            await CarregarDetalheAsync(Detalhe.Id);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    /// <summary>Pacote do mês para o contador: XMLs, DANFSe, eventos e resumo.csv.</summary>
    [RelayCommand]
    private async Task PacoteContadorAsync()
    {
        if (EmissorId is not { } emissorId)
        {
            NotaAcoes.Aviso("Escolha o emissor para gerar o pacote do contador.");
            return;
        }
        var competencia = CompetenciaAte ?? CompetenciaDe ?? DateTime.Today;
        IsLoading = true;
        try
        {
            sessao.Nfse.Exigir(emissorId, AcaoNfse.Ver);
            var pacote = await pacoteService.GerarAsync(emissorId, competencia, sessao.NomeUsuario);
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = $"Pacote do contador — {competencia:MM/yyyy}",
                FileName = pacote.NomeArquivo,
                Filter = "Arquivo ZIP (*.zip)|*.zip",
            };
            if (dlg.ShowDialog() != true) return;
            await System.IO.File.WriteAllBytesAsync(dlg.FileName, pacote.Zip);
            var msg = $"{pacote.QtdeNotas} nota(s) de {competencia:MM/yyyy} salvas em {System.IO.Path.GetFileName(dlg.FileName)}.";
            if (pacote.QtdeSemPdf > 0)
                msg += $"\n\n{pacote.QtdeSemPdf} nota(s) ainda sem DANFSe guardado: abra o PDF da nota uma vez para baixá-lo e gere o pacote de novo.";
            System.Windows.MessageBox.Show(msg, "Pacote do contador", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
        finally { IsLoading = false; }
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
