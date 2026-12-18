using System.Collections.ObjectModel;
using System.Windows;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AnalistaPalmaseg.App.ViewModels;

public record ChaveItemVm(ChaveApiNfse Chave)
{
    public string Nome => Chave.Nome;
    public string Emissor => Chave.Emissor?.RazaoSocial ?? "";
    public string Prefixo => $"nfse_{Chave.Prefixo}_…";
    public string Permissao => Chave.PermiteCancelar ? "Emitir e cancelar" : "Emitir";
    public string Criada => $"{Chave.CriadaEm:dd/MM/yyyy}{(Chave.CriadaPor is null ? "" : " por " + Chave.CriadaPor)}";
    public string UltimoUso => Chave.UltimoUsoEm is { } u ? u.ToString("dd/MM/yyyy HH:mm") : "Nunca usada";
    public string Situacao => Chave.RevogadaEm is { } r ? $"Revogada em {r:dd/MM/yyyy}" : "Ativa";
    public bool Revogada => Chave.RevogadaEm is not null;
}

public record WebhookItemVm(WebhookNfse Webhook)
{
    public string Nome => Webhook.Nome;
    public string Url => Webhook.Url;
    public string Emissor => Webhook.Emissor?.RazaoSocial ?? "Todos os CNPJs";
    public string Eventos => Webhook.Eventos == EventosWebhook.Todos ? "Todos"
        : string.Join(", ", new[]
        {
            Webhook.Eventos.HasFlag(EventosWebhook.NotaAutorizada) ? "autorizada" : null,
            Webhook.Eventos.HasFlag(EventosWebhook.NotaRejeitada) ? "rejeitada" : null,
            Webhook.Eventos.HasFlag(EventosWebhook.NotaCancelada) ? "cancelada" : null,
            Webhook.Eventos.HasFlag(EventosWebhook.NotaSubstituida) ? "substituída" : null,
        }.OfType<string>());
    public string Situacao => Webhook.Ativo ? "Ativo" : "Desativado";
}

public record EntregaItemVm(EntregaWebhookNfse Entrega)
{
    public DateTime Quando => Entrega.CriadaEm;
    public string Webhook => Entrega.Webhook?.Nome ?? "";
    public string Evento => Entrega.Evento;
    public string Nota => Entrega.NotaId is { } n ? $"#{n}" : "—";
    public StatusEntregaWebhook Status => Entrega.Status;
    public string Situacao => Entrega.Status switch
    {
        StatusEntregaWebhook.Entregue => $"Entregue {Entrega.EntregueEm:dd/MM HH:mm}",
        StatusEntregaWebhook.Falhou => "Falhou",
        _ => Entrega.ProximaTentativaEm is { } p ? $"Nova tentativa {p:dd/MM HH:mm}" : "Na fila",
    };
    public int Tentativas => Entrega.Tentativas;
    public string Http => Entrega.UltimoStatusHttp?.ToString() ?? "—";
    public string? Erro => Entrega.UltimoErro;
}

/// <summary>Configuração › Integrações: chaves de API, webhooks e conferência pedido → nota → aviso.</summary>
public partial class IntegracoesNfseViewModel(
    ChaveApiNfseService chaveService,
    WebhookNfseService webhookService,
    ApiNfseService apiService,
    EmissorNfseService emissorService,
    SessaoService sessao) : ObservableObject
{
    public ObservableCollection<KeyValuePair<int?, string>> Emissores { get; } = [];
    public ObservableCollection<KeyValuePair<int?, string>> EmissoresComTodos { get; } = [];

    // ── Chaves ──
    public ObservableCollection<ChaveItemVm> Chaves { get; } = [];
    [ObservableProperty] private ChaveItemVm? _chaveSelecionada;
    [ObservableProperty] private int? _chaveEmissorId;
    [ObservableProperty] private string _chaveNome = string.Empty;
    [ObservableProperty] private bool _chavePermiteCancelar;
    /// <summary>Texto da chave recém-criada (só aparece uma vez).</summary>
    [ObservableProperty] private string? _chaveCriada;

    // ── Webhooks ──
    public ObservableCollection<WebhookItemVm> Webhooks { get; } = [];
    public ObservableCollection<EntregaItemVm> Entregas { get; } = [];
    [ObservableProperty] private WebhookItemVm? _webhookSelecionado;
    [ObservableProperty] private EntregaItemVm? _entregaSelecionada;
    [ObservableProperty] private int _webhookId;
    [ObservableProperty] private string _webhookNome = string.Empty;
    [ObservableProperty] private string _webhookUrl = "https://";
    [ObservableProperty] private int? _webhookEmissorId;
    [ObservableProperty] private bool _eventoAutorizada = true;
    [ObservableProperty] private bool _eventoRejeitada = true;
    [ObservableProperty] private bool _eventoCancelada = true;
    [ObservableProperty] private bool _eventoSubstituida = true;
    [ObservableProperty] private bool _webhookAtivo = true;
    [ObservableProperty] private string? _segredoWebhook;
    [ObservableProperty] private bool _soFalhas;

    // ── Conferência ──
    public ObservableCollection<LinhaConferenciaApi> Conferencia { get; } = [];
    [ObservableProperty] private int? _conferenciaEmissorId;
    [ObservableProperty] private DateTime? _conferenciaDe = DateTime.Today.AddDays(-30);
    [ObservableProperty] private DateTime? _conferenciaAte = DateTime.Today;
    [ObservableProperty] private bool _soAtencao;
    [ObservableProperty] private string _resumoConferencia = string.Empty;

    public async Task CarregarAsync()
    {
        if (!sessao.Nfse.IsAdmin) return;
        try
        {
            var emissores = await emissorService.GetTodosAsync();
            Emissores.Clear();
            EmissoresComTodos.Clear();
            EmissoresComTodos.Add(new(null, "Todos os CNPJs"));
            foreach (var e in emissores)
            {
                Emissores.Add(new(e.Id, e.RazaoSocial));
                EmissoresComTodos.Add(new(e.Id, e.RazaoSocial));
            }
            ChaveEmissorId ??= Emissores.FirstOrDefault().Key;
            await CarregarChavesAsync();
            await CarregarWebhooksAsync();
            await ConferirAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    // ── Chaves ──

    private async Task CarregarChavesAsync()
    {
        var lista = await chaveService.ListarAsync();
        Chaves.Clear();
        foreach (var c in lista) Chaves.Add(new ChaveItemVm(c));
    }

    [RelayCommand]
    private async Task CriarChaveAsync()
    {
        if (ChaveEmissorId is not { } emissorId) { NotaAcoes.Aviso("Escolha o CNPJ da chave."); return; }
        try
        {
            sessao.Nfse.Exigir(0, AcaoNfse.Configurar);
            var criada = await chaveService.CriarAsync(emissorId, ChaveNome, ChavePermiteCancelar, sessao.NomeUsuario);
            ChaveCriada = criada.Segredo;
            ChaveNome = string.Empty;
            ChavePermiteCancelar = false;
            await CarregarChavesAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private void CopiarChave()
    {
        if (ChaveCriada is null) return;
        try { Clipboard.SetText(ChaveCriada); } catch { /* área de transferência ocupada por outro app */ }
    }

    [RelayCommand]
    private void FecharChaveCriada() => ChaveCriada = null;

    [RelayCommand]
    private async Task RevogarChaveAsync()
    {
        if (ChaveSelecionada is not { Revogada: false } item) return;
        if (MessageBox.Show($"Revogar a chave \"{item.Nome}\" ({item.Emissor})? O integrador perde o acesso na hora.",
                "Revogar chave", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            sessao.Nfse.Exigir(0, AcaoNfse.Configurar);
            await chaveService.RevogarAsync(item.Chave.Id, sessao.NomeUsuario);
            await CarregarChavesAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    // ── Webhooks ──

    private async Task CarregarWebhooksAsync()
    {
        var id = WebhookSelecionado?.Webhook.Id;
        var lista = await webhookService.ListarAsync();
        Webhooks.Clear();
        foreach (var w in lista) Webhooks.Add(new WebhookItemVm(w));
        if (id is not null) WebhookSelecionado = Webhooks.FirstOrDefault(w => w.Webhook.Id == id);
        await CarregarEntregasAsync();
    }

    partial void OnWebhookSelecionadoChanged(WebhookItemVm? value)
    {
        SegredoWebhook = null;
        if (value is null) return;
        var w = value.Webhook;
        WebhookId = w.Id;
        WebhookNome = w.Nome;
        WebhookUrl = w.Url;
        WebhookEmissorId = w.EmissorId;
        EventoAutorizada = w.Eventos.HasFlag(EventosWebhook.NotaAutorizada);
        EventoRejeitada = w.Eventos.HasFlag(EventosWebhook.NotaRejeitada);
        EventoCancelada = w.Eventos.HasFlag(EventosWebhook.NotaCancelada);
        EventoSubstituida = w.Eventos.HasFlag(EventosWebhook.NotaSubstituida);
        WebhookAtivo = w.Ativo;
        _ = CarregarEntregasAsync();
    }

    partial void OnSoFalhasChanged(bool value) => _ = CarregarEntregasAsync();

    [RelayCommand]
    private async Task CarregarEntregasAsync()
    {
        try
        {
            var lista = await webhookService.GetEntregasAsync(WebhookSelecionado?.Webhook.Id, SoFalhas ? StatusEntregaWebhook.Falhou : null);
            Entregas.Clear();
            foreach (var e in lista) Entregas.Add(new EntregaItemVm(e));
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private void NovoWebhook()
    {
        WebhookSelecionado = null;
        WebhookId = 0;
        WebhookNome = string.Empty;
        WebhookUrl = "https://";
        WebhookEmissorId = null;
        EventoAutorizada = EventoRejeitada = EventoCancelada = EventoSubstituida = true;
        WebhookAtivo = true;
        SegredoWebhook = null;
        _ = CarregarEntregasAsync();
    }

    [RelayCommand]
    private async Task SalvarWebhookAsync()
    {
        try
        {
            sessao.Nfse.Exigir(0, AcaoNfse.Configurar);
            var eventos = (EventoAutorizada ? EventosWebhook.NotaAutorizada : 0) | (EventoRejeitada ? EventosWebhook.NotaRejeitada : 0)
                | (EventoCancelada ? EventosWebhook.NotaCancelada : 0) | (EventoSubstituida ? EventosWebhook.NotaSubstituida : 0);
            var salvo = await webhookService.SalvarAsync(new WebhookNfse
            {
                Id = WebhookId, Nome = WebhookNome, Url = WebhookUrl, EmissorId = WebhookEmissorId, Eventos = eventos, Ativo = WebhookAtivo,
            }, sessao.NomeUsuario);
            var segredo = salvo.SegredoNovo;
            WebhookSelecionado = null;
            await CarregarWebhooksAsync();
            WebhookSelecionado = Webhooks.FirstOrDefault(w => w.Webhook.Id == salvo.Webhook.Id);
            SegredoWebhook = segredo;
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task NovoSegredoAsync()
    {
        if (WebhookSelecionado is not { } item) return;
        if (MessageBox.Show($"Gerar um novo segredo para \"{item.Nome}\"? O integrador precisa trocar o segredo dele, senão vai recusar os avisos.",
                "Novo segredo", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            sessao.Nfse.Exigir(0, AcaoNfse.Configurar);
            SegredoWebhook = await webhookService.GerarNovoSegredoAsync(item.Webhook.Id, sessao.NomeUsuario);
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private void CopiarSegredo()
    {
        if (SegredoWebhook is null) return;
        try { Clipboard.SetText(SegredoWebhook); } catch { }
    }

    [RelayCommand]
    private async Task ExcluirWebhookAsync()
    {
        if (WebhookSelecionado is not { } item) return;
        if (MessageBox.Show($"Excluir o webhook \"{item.Nome}\" e o histórico de avisos dele?", "Excluir webhook",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            sessao.Nfse.Exigir(0, AcaoNfse.Configurar);
            await webhookService.ExcluirAsync(item.Webhook.Id, sessao.NomeUsuario);
            NovoWebhook();
            await CarregarWebhooksAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task EnviarTesteAsync()
    {
        if (WebhookSelecionado is not { } item) return;
        try
        {
            await webhookService.EnviarTesteAsync(item.Webhook.Id);
            await CarregarEntregasAsync();
            NotaAcoes.Aviso("Aviso de teste na fila. Ele sai em alguns segundos (se a fila estiver rodando nesta estação ou no servidor da API); clique em Atualizar para ver o resultado.");
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    [RelayCommand]
    private async Task ReenviarAsync()
    {
        if (EntregaSelecionada is not { } e) return;
        try
        {
            await webhookService.ReenviarAsync(e.Entrega.Id);
            await CarregarEntregasAsync();
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }

    // ── Conferência ──

    partial void OnSoAtencaoChanged(bool value) => _ = ConferirAsync();

    [RelayCommand]
    private async Task ConferirAsync()
    {
        try
        {
            var linhas = await apiService.ConferirAsync(ConferenciaEmissorId, ConferenciaDe, ConferenciaAte);
            var atencao = linhas.Count(l => l.Atencao);
            Conferencia.Clear();
            foreach (var l in SoAtencao ? linhas.Where(l => l.Atencao) : linhas) Conferencia.Add(l);
            ResumoConferencia = linhas.Count == 0 ? "Nenhum pedido pela API no período."
                : $"{linhas.Count} pedido(s) · {linhas.Count(l => l.StatusNota == StatusNota.Autorizada)} autorizada(s) · " +
                  $"{linhas.Count(l => l.Situacao == SituacaoPedidoApi.Recusado)} recusado(s) · " +
                  (atencao == 0 ? "nada pendente" : atencao == 1 ? "1 precisa de atenção" : $"{atencao} precisam de atenção");
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }
}
