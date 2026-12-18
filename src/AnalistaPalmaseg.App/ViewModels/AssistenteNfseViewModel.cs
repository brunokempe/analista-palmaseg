using System.Collections.ObjectModel;
using System.Windows;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Rascunho de nota no chat: só vira nota quando a pessoa clica em Emitir.</summary>
public partial class RascunhoChatVm(RascunhoNotaAssistente r, AssistenteNfseViewModel dono) : ObservableObject
{
    public RascunhoNotaAssistente R { get; } = r;
    public string Titulo => R.Titulo;
    public string Detalhe => R.Detalhe;
    public string Descricao => R.Pedido.Descricao;
    public string Avisos => string.Join(Environment.NewLine, R.Avisos.Select(a => "• " + a));
    public bool TemAvisos => R.Avisos.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Pendente), nameof(Emitida))]
    private string _situacao = "Rascunho: ainda não emitido";
    [ObservableProperty] private int? _notaId;

    public bool Pendente => NotaId is null && !Descartado;
    public bool Emitida => NotaId is not null;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Pendente))] private bool _descartado;

    [RelayCommand] private Task EmitirAsync() => dono.EmitirAsync(this);
    [RelayCommand] private void Descartar() { Descartado = true; Situacao = "Descartado"; }
    [RelayCommand] private Task AbrirNotaAsync() => NotaId is { } id && dono.AbrirNota is { } abrir ? abrir(id) : Task.CompletedTask;
}

public record MensagemChatVm(bool EhUsuario, string Texto, string? Consultas = null, RascunhoChatVm? Rascunho = null, bool Erro = false)
{
    public bool TemConsultas => !string.IsNullOrEmpty(Consultas);
    public bool TemTexto => !string.IsNullOrEmpty(Texto);
}

/// <summary>Notas fiscais › Assistente: perguntas e rascunhos de nota em linguagem natural (IA pelo OpenRouter).</summary>
public partial class AssistenteNfseViewModel(AssistenteNfseService assistente, SessaoService sessao) : ObservableObject
{
    private ConversaAssistenteNfse? _conversa;
    private CancellationTokenSource? _cts;

    public Func<int, Task>? AbrirNota { get; set; }

    public ObservableCollection<MensagemChatVm> Mensagens { get; } = [];

    public IReadOnlyList<string> Exemplos { get; } =
    [
        "Quanto foi emitido este mês, por CNPJ?",
        "Quais notas estão há mais de 60 dias sem receber?",
        "Tem nota rejeitada que eu precise corrigir?",
        "Emite uma nota de R$ 350,00 para o Fulano, comissão da apólice 123",
    ];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnviarCommand))]
    private string _pergunta = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnviarCommand))]
    [NotifyPropertyChangedFor(nameof(Vazia))]
    private bool _enviando;

    [ObservableProperty] private string _consumo = string.Empty;

    public bool Vazia => Mensagens.Count == 0 && !Enviando;

    public Task CarregarAsync()
    {
        _conversa ??= assistente.NovaConversa(sessao.Nfse, sessao.NomeUsuario);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void NovaConversa()
    {
        _cts?.Cancel();
        _conversa = assistente.NovaConversa(sessao.Nfse, sessao.NomeUsuario);
        Mensagens.Clear();
        Consumo = string.Empty;
        OnPropertyChanged(nameof(Vazia));
    }

    [RelayCommand]
    private Task UsarExemploAsync(string exemplo)
    {
        Pergunta = exemplo;
        return EnviarAsync();
    }

    private bool PodeEnviar() => !Enviando && !string.IsNullOrWhiteSpace(Pergunta);

    [RelayCommand(CanExecute = nameof(PodeEnviar))]
    private async Task EnviarAsync()
    {
        var texto = Pergunta.Trim();
        if (texto.Length == 0 || Enviando) return;
        _conversa ??= assistente.NovaConversa(sessao.Nfse, sessao.NomeUsuario);
        var conversa = _conversa;
        Mensagens.Add(new MensagemChatVm(true, texto));
        Pergunta = string.Empty;
        Enviando = true;
        _cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var r = await conversa.EnviarAsync(texto, _cts.Token);
            if (!ReferenceEquals(conversa, _conversa)) return;   // a pessoa começou outra conversa
            var consultas = r.Consultas.Count == 0 ? null : "Consultou: " + string.Join(", ", r.Consultas.Distinct());
            Mensagens.Add(new MensagemChatVm(false, r.Texto, consultas));
            foreach (var rascunho in r.NovosRascunhos)
                Mensagens.Add(new MensagemChatVm(false, string.Empty, Rascunho: new RascunhoChatVm(rascunho, this)));
            Consumo = $"Nesta conversa: {conversa.TokensEntrada + conversa.TokensSaida:N0} tokens";
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(conversa, _conversa))
                Mensagens.Add(new MensagemChatVm(false, "A resposta demorou demais e foi interrompida. Tente uma pergunta mais curta.", Erro: true));
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(conversa, _conversa))
                Mensagens.Add(new MensagemChatVm(false, ex.Message, Erro: true));
        }
        finally
        {
            Enviando = false;
        }
    }

    internal async Task EmitirAsync(RascunhoChatVm item)
    {
        if (_conversa is null || !item.Pendente) return;
        var r = item.R;
        var avisos = r.Avisos.Count == 0 ? "" : "\n\nAtenção:\n" + item.Avisos;
        if (MessageBox.Show(
                $"Emitir esta nota?\n\n{r.Tomador} ({r.TomadorDocumento})\n{r.Detalhe}\n\n{r.Pedido.Descricao}{avisos}",
                "Emitir nota do assistente", MessageBoxButton.YesNo,
                r.Avisos.Count == 0 ? MessageBoxImage.Question : MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            var nota = await assistente.EmitirRascunhoAsync(_conversa, r);
            item.NotaId = nota.Id;
            item.Situacao = $"Enviada para a fila (DPS {nota.SerieDps}-{nota.NumeroDps}). Acompanhe em Notas.";
        }
        catch (Exception ex) { NotaAcoes.Aviso(ex.Message); }
    }
}
