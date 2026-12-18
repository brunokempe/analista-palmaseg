using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Xml;
using AnalistaPalmaseg.App.Views;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using AnalistaPalmaseg.Core.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Linha da lista de notas recentes.</summary>
public class NotaItemVm(NotaFiscalServico n)
{
    public NotaFiscalServico Nota { get; } = n;
    public int Id => Nota.Id;
    public string Dps => Nota.NumeroDps is { } num ? $"{Nota.SerieDps}-{num}" : "—";
    public string NumeroNfse => Nota.NumeroNfse ?? "—";
    public string Tomador => Nota.Tomador?.Nome ?? "";
    public string Documento => DocumentoFiscal.Formatar(Nota.Tomador?.Documento);
    public DateTime Competencia => Nota.Competencia;
    public decimal Valor => Nota.ValorServico;
    public StatusNota Status => Nota.Status;
    public bool Homologacao => Nota.Ambiente == AmbienteNfse.Homologacao;

    public string StatusTexto => Nota.Status switch
    {
        StatusNota.NaFila when Nota.Tentativas > 0 => $"Na fila (tentativa {Nota.Tentativas + 1})",
        StatusNota.NaFila => "Na fila",
        StatusNota.Transmitindo => "Transmitindo",
        StatusNota.Autorizada => "Autorizada",
        StatusNota.Rejeitada => "Rejeitada",
        StatusNota.Erro => "Erro",
        StatusNota.Cancelada => "Cancelada",
        StatusNota.Substituida => "Substituída",
        _ => "Rascunho",
    };

    public string? Mensagem => Nota.Status switch
    {
        StatusNota.Rejeitada or StatusNota.Erro or StatusNota.NaFila => Nota.MensagemRejeicao,
        _ => Nota.Alertas,
    };
}

/// <summary>Notas Fiscais › Emitir nota: emissão manual, fila e ações sobre as notas.</summary>
public partial class EmitirNotaViewModel : ObservableObject
{
    private readonly EmissorNfseService _emissorService;
    private readonly CadastroNfseService _cadastroService;
    private readonly NotaFiscalService _notaService;
    private readonly SessaoService _sessao;
    private readonly DispatcherTimer _timer;
    private AliquotaMensal? _aliquota;

    public EmitirNotaViewModel(EmissorNfseService emissorService, CadastroNfseService cadastroService,
        NotaFiscalService notaService, SessaoService sessao)
    {
        _emissorService = emissorService;
        _cadastroService = cadastroService;
        _notaService = notaService;
        _sessao = sessao;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _timer.Tick += async (_, _) => await AtualizarNotasAsync();
    }

    [ObservableProperty] private bool _isLoading;

    public ObservableCollection<EmissorNfse> Emissores { get; } = [];
    public ObservableCollection<ServicoNfse> Servicos { get; } = [];
    public ObservableCollection<Tomador> Tomadores { get; } = [];
    public ObservableCollection<NotaItemVm> Notas { get; } = [];

    [ObservableProperty] private EmissorNfse? _emissorSelecionado;
    [ObservableProperty] private string? _avisoBloqueio;
    [ObservableProperty] private bool _homologacao;

    // Formulário
    [ObservableProperty] private ServicoNfse? _servicoSelecionado;
    [ObservableProperty] private Tomador? _tomadorSelecionado;
    [ObservableProperty] private DateTime _competencia = DateTime.Today;
    [ObservableProperty] private decimal _valorServico;
    [ObservableProperty] private decimal _desconto;
    [ObservableProperty] private bool _issRetido;
    [ObservableProperty] private string _descricao = string.Empty;

    // Novo tomador rápido
    [ObservableProperty] private bool _novoTomadorAberto;
    [ObservableProperty] private string _novoTomadorDocumento = string.Empty;
    [ObservableProperty] private string _novoTomadorNome = string.Empty;

    // Prévia dos valores
    [ObservableProperty] private decimal _previaIss;
    [ObservableProperty] private decimal _previaTributos;
    [ObservableProperty] private decimal _previaLiquido;
    [ObservableProperty] private string _previaAliquotas = string.Empty;

    // Modo: nova, corrigir (rejeitada) ou substituir (autorizada)
    private int? _notaCorrigirId;
    private (int Id, string Codigo, string Motivo)? _substituir;
    [ObservableProperty] private string _modoTexto = "Nova nota";
    [ObservableProperty] private string _textoBotaoEmitir = "EMITIR NOTA";
    [ObservableProperty] private bool _emModoEspecial;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PodeCancelar), nameof(PodeSubstituir), nameof(PodeCorrigir), nameof(TemDocumentos))]
    private NotaItemVm? _notaSelecionada;

    public bool PodeCancelar => NotaSelecionada?.Status == StatusNota.Autorizada;
    public bool PodeSubstituir => NotaSelecionada?.Status == StatusNota.Autorizada;
    public bool PodeCorrigir => NotaSelecionada?.Status is StatusNota.Rejeitada or StatusNota.Erro;
    public bool TemDocumentos => NotaSelecionada?.Nota.ChaveAcesso is not null;

    // ── Carga ─────────────────────────────────────────────────────────

    public async Task CarregarAsync()
    {
        IsLoading = true;
        try
        {
            var atual = EmissorSelecionado?.Id;
            Emissores.Clear();
            foreach (var e in await _emissorService.GetTodosAsync(somenteAtivos: true)) Emissores.Add(e);
            EmissorSelecionado = Emissores.FirstOrDefault(e => e.Id == atual) ?? Emissores.FirstOrDefault();
            if (EmissorSelecionado is null)
                AvisoBloqueio = "Nenhum emissor ativo. Um administrador precisa cadastrar o CNPJ em Notas fiscais › Configuração.";
            await CarregarTomadoresAsync();
            await AtualizarNotasAsync();
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    partial void OnEmissorSelecionadoChanged(EmissorNfse? value)
    {
        Homologacao = value?.Ambiente == AmbienteNfse.Homologacao;
        _ = CarregarEmissorAsync();
    }

    private async Task CarregarEmissorAsync()
    {
        Servicos.Clear();
        if (EmissorSelecionado is not { } emissor) return;
        try
        {
            foreach (var s in await _cadastroService.GetServicosAsync(emissor.Id, somenteAtivos: true)) Servicos.Add(s);
            ServicoSelecionado ??= Servicos.FirstOrDefault();
            await AtualizarChecklistEAliquotaAsync();
            await AtualizarNotasAsync();
        }
        catch (Exception ex) { Erro(ex); }
    }

    private async Task CarregarTomadoresAsync()
    {
        var sel = TomadorSelecionado?.Id;
        Tomadores.Clear();
        foreach (var t in await _cadastroService.GetTomadoresAsync(limite: 2000)) Tomadores.Add(t);
        TomadorSelecionado = Tomadores.FirstOrDefault(t => t.Id == sel);
    }

    partial void OnCompetenciaChanged(DateTime value) => _ = AtualizarChecklistEAliquotaAsync();

    private async Task AtualizarChecklistEAliquotaAsync()
    {
        if (EmissorSelecionado is not { } emissor) return;
        try
        {
            var checklist = await _emissorService.GetChecklistAsync(emissor.Id, Competencia);
            AvisoBloqueio = checklist.Liberado
                ? null
                : "Emissão bloqueada: " + string.Join(" · ", checklist.Itens.Where(i => !i.Ok)
                    .Select(i => i.Detalhe ?? i.Descricao));
            _aliquota = await _emissorService.GetAliquotaAsync(emissor.Id, Competencia.Year, Competencia.Month);
            RecalcularPrevia();
        }
        catch (Exception ex) { AvisoBloqueio = ex.Message; }
    }

    partial void OnServicoSelecionadoChanged(ServicoNfse? value)
    {
        if (value is null || EmModoEspecial) return;
        IssRetido = value.IssRetidoPadrao;
        if (string.IsNullOrWhiteSpace(Descricao)) Descricao = value.DescricaoPadrao;
    }

    partial void OnValorServicoChanged(decimal value) => RecalcularPrevia();
    partial void OnDescontoChanged(decimal value) => RecalcularPrevia();
    partial void OnIssRetidoChanged(bool value) => RecalcularPrevia();

    private void RecalcularPrevia()
    {
        var iss = _aliquota?.AliquotaIss ?? 0m;
        var trib = _aliquota?.AliquotaTributosSimples ?? 0m;
        PreviaIss = NfseRegras.ValorIss(ValorServico, Desconto, iss);
        PreviaTributos = NfseRegras.TributosEstimados(ValorServico, Desconto, trib);
        PreviaLiquido = NfseRegras.ValorLiquido(ValorServico, Desconto, PreviaIss, IssRetido);
        PreviaAliquotas = _aliquota is null
            ? $"Sem alíquota para {Competencia:MM/yyyy}"
            : $"ISS {iss:0.##}% · tributos {trib:0.##}% ({Competencia:MM/yyyy})";
    }

    // ── Tomador rápido ────────────────────────────────────────────────

    [RelayCommand]
    private void AlternarNovoTomador() => NovoTomadorAberto = !NovoTomadorAberto;

    [RelayCommand]
    private async Task SalvarNovoTomadorAsync()
    {
        try
        {
            var existente = await _cadastroService.GetTomadorPorDocumentoAsync(NovoTomadorDocumento);
            var tomador = existente
                ?? await _cadastroService.TomadorDoClienteAsync(NovoTomadorDocumento)
                ?? new Tomador { Documento = NovoTomadorDocumento, Nome = NovoTomadorNome };
            if (existente is null)
            {
                if (!string.IsNullOrWhiteSpace(NovoTomadorNome)) tomador.Nome = NovoTomadorNome;
                tomador = await _cadastroService.SalvarTomadorAsync(tomador);
            }
            await CarregarTomadoresAsync();
            TomadorSelecionado = Tomadores.FirstOrDefault(t => t.Id == tomador.Id);
            NovoTomadorAberto = false;
            NovoTomadorDocumento = NovoTomadorNome = string.Empty;
        }
        catch (Exception ex) { Erro(ex); }
    }

    // ── Emitir / corrigir / substituir ────────────────────────────────

    [RelayCommand]
    private async Task EmitirAsync()
    {
        if (EmissorSelecionado is null || ServicoSelecionado is null || TomadorSelecionado is null)
        {
            Aviso("Preencha emissor, serviço e tomador.");
            return;
        }
        var pedido = new PedidoEmissao(EmissorSelecionado.Id, ServicoSelecionado.Id, TomadorSelecionado.Id,
            Competencia, ValorServico, Desconto, IssRetido, Descricao);

        if (EmissorSelecionado.Ambiente == AmbienteNfse.Producao && MessageBox.Show(
                $"Emitir NFS-e em PRODUÇÃO (com valor fiscal)?\n\n{TomadorSelecionado.Nome}\nValor: {ValorServico:C2}",
                "Confirmar emissão", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsLoading = true;
        try
        {
            if (_notaCorrigirId is { } id)
                await _notaService.CorrigirEReenviarAsync(id, pedido, _sessao.NomeUsuario);
            else if (_substituir is { } s)
                await _notaService.SubstituirAsync(s.Id, pedido, s.Codigo, s.Motivo, _sessao.NomeUsuario);
            else
                await _notaService.EmitirAsync(pedido, _sessao.NomeUsuario);

            LimparFormulario();
            await AtualizarNotasAsync();
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private void LimparFormulario()
    {
        _notaCorrigirId = null;
        _substituir = null;
        EmModoEspecial = false;
        ModoTexto = "Nova nota";
        TextoBotaoEmitir = "EMITIR NOTA";
        ValorServico = 0;
        Desconto = 0;
        Descricao = ServicoSelecionado?.DescricaoPadrao ?? string.Empty;
        IssRetido = ServicoSelecionado?.IssRetidoPadrao ?? false;
        TomadorSelecionado = null;
        Competencia = DateTime.Today;
    }

    [RelayCommand]
    private void Corrigir()
    {
        if (NotaSelecionada is not { } item || !PodeCorrigir) return;
        CarregarNoFormulario(item.Nota);
        _notaCorrigirId = item.Id;
        _substituir = null;
        EmModoEspecial = true;
        ModoTexto = $"Corrigindo a DPS {item.Dps}: {item.Mensagem}";
        TextoBotaoEmitir = "CORRIGIR E REENVIAR";
    }

    [RelayCommand]
    private void Substituir()
    {
        if (NotaSelecionada is not { } item || !PodeSubstituir) return;
        var dlg = new MotivoNfseDialog("Substituir NFS-e",
            $"A NFS-e {item.NumeroNfse} será substituída por uma nova. Quando a nova for autorizada, a original fica como \"Substituída\".",
            [
                new("01", "01 · Desenquadramento do Simples Nacional"),
                new("02", "02 · Enquadramento no Simples Nacional"),
                new("03", "03 · Inclusão retroativa de imunidade/isenção"),
                new("04", "04 · Exclusão retroativa de imunidade/isenção"),
                new("05", "05 · Rejeição pelo tomador/intermediário"),
                new("99", "99 · Outros (descrever)"),
            ], "Continuar", descricaoObrigatoria: false)
        { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;

        CarregarNoFormulario(item.Nota);
        _notaCorrigirId = null;
        _substituir = (item.Id, dlg.Codigo, dlg.Motivo);
        EmModoEspecial = true;
        ModoTexto = $"Substituindo a NFS-e {item.NumeroNfse}: ajuste os dados e emita a substituta";
        TextoBotaoEmitir = "EMITIR SUBSTITUTA";
    }

    private void CarregarNoFormulario(NotaFiscalServico n)
    {
        // A lista já é filtrada pelo emissor atual; trocar aqui recarregaria (e limparia) os serviços.
        if (EmissorSelecionado?.Id != n.EmissorId)
            EmissorSelecionado = Emissores.FirstOrDefault(e => e.Id == n.EmissorId) ?? EmissorSelecionado;
        ServicoSelecionado = Servicos.FirstOrDefault(s => s.Id == n.ServicoId) ?? ServicoSelecionado;
        TomadorSelecionado = Tomadores.FirstOrDefault(t => t.Id == n.TomadorId);
        Competencia = n.Competencia;
        ValorServico = n.ValorServico;
        Desconto = n.DescontoIncondicionado;
        IssRetido = n.IssRetido;
        Descricao = n.Descricao;
    }

    [RelayCommand]
    private async Task CancelarNotaAsync()
    {
        if (NotaSelecionada is not { } item || !PodeCancelar) return;
        var dlg = new MotivoNfseDialog("Cancelar NFS-e",
            $"Cancelar a NFS-e {item.NumeroNfse} de {item.Tomador} ({item.Valor:C2})? O cancelamento é registrado na Sefin e não pode ser desfeito.",
            [
                new("1", "1 · Erro na emissão"),
                new("2", "2 · Serviço não prestado"),
                new("9", "9 · Outros"),
            ], "Cancelar nota", descricaoObrigatoria: true)
        { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;

        IsLoading = true;
        try
        {
            var ev = await _notaService.CancelarAsync(item.Id, dlg.Codigo, dlg.Motivo, _sessao.NomeUsuario);
            if (ev.Status == StatusEventoNfse.Registrado)
                MessageBox.Show("Cancelamento registrado.", "NFS-e", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                Aviso($"Cancelamento não registrado: {ev.MensagemErro}");
            await AtualizarNotasAsync();
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    // ── Documentos ────────────────────────────────────────────────────

    [RelayCommand]
    private async Task AbrirDanfseAsync()
    {
        if (NotaSelecionada is not { } item || !TemDocumentos) return;
        IsLoading = true;
        try
        {
            var pdf = await _notaService.ObterDanfseAsync(item.Id);
            var caminho = Path.Combine(Path.GetTempPath(), $"DANFSe-{item.Nota.ChaveAcesso}.pdf");
            await File.WriteAllBytesAsync(caminho, pdf);
            Process.Start(new ProcessStartInfo(caminho) { UseShellExecute = true });
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task SalvarXmlAsync(string? qual)
    {
        if (NotaSelecionada is not { } item) return;
        var (dps, nfse) = await _notaService.ObterXmlsAsync(item.Id);
        var xml = qual == "dps" ? dps : nfse;
        if (xml is null)
        {
            Aviso("XML ainda não disponível para esta nota.");
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = qual == "dps" ? $"DPS-{item.Dps}.xml" : $"NFSe-{item.Nota.ChaveAcesso}.xml",
            Filter = "XML (*.xml)|*.xml",
        };
        if (dlg.ShowDialog() == true) await File.WriteAllTextAsync(dlg.FileName, xml);
    }

    [RelayCommand]
    private void ConsultaPublica()
    {
        if (NotaSelecionada?.Nota.ChaveAcesso is { } chave)
            Process.Start(new ProcessStartInfo(SefinClient.UrlConsultaPublica(chave)) { UseShellExecute = true });
    }

    [RelayCommand]
    private void CopiarChave()
    {
        if (NotaSelecionada?.Nota.ChaveAcesso is { } chave) Clipboard.SetText(chave);
    }

    // ── Importar nota anterior (XML) ──────────────────────────────────

    [RelayCommand]
    private async Task ImportarXmlAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Nota anterior (XML da NFS-e ou da DPS)",
            Filter = "XML (*.xml)|*.xml",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var doc = new XmlDocument();
            doc.Load(dlg.FileName);
            string? Valor(string caminho) => doc.SelectSingleNode(caminho)?.InnerText;
            // DPS fica dentro da NFS-e; procura pelo nome local para aceitar os dois.
            var doc_ = Valor("//*[local-name()='toma']/*[local-name()='CNPJ' or local-name()='CPF']");
            var nome = Valor("//*[local-name()='toma']/*[local-name()='xNome']");
            var vServ = Valor("//*[local-name()='vServPrest']/*[local-name()='vServ']");
            var desc = Valor("//*[local-name()='cServ']/*[local-name()='xDescServ']");
            var cTrib = Valor("//*[local-name()='cServ']/*[local-name()='cTribNac']");
            if (doc_ is null || vServ is null)
                throw new InvalidOperationException("O arquivo não parece ser um XML de NFS-e/DPS nacional.");

            var tomador = await _cadastroService.GarantirTomadorAsync(new Tomador { Documento = doc_, Nome = nome ?? doc_ });
            await CarregarTomadoresAsync();
            TomadorSelecionado = Tomadores.FirstOrDefault(t => t.Id == tomador.Id);
            ServicoSelecionado = Servicos.FirstOrDefault(s => s.CodigoTributacaoNacional == cTrib) ?? ServicoSelecionado;
            ValorServico = decimal.Parse(vServ, System.Globalization.CultureInfo.InvariantCulture);
            Descricao = desc ?? Descricao;
            Competencia = DateTime.Today;
        }
        catch (Exception ex) { Erro(ex); }
    }

    // ── Lista de notas ────────────────────────────────────────────────

    [RelayCommand]
    private async Task AtualizarNotasAsync()
    {
        try
        {
            var selecionada = NotaSelecionada?.Id;
            var notas = await _notaService.GetRecentesAsync(EmissorSelecionado?.Id);
            Notas.Clear();
            foreach (var n in notas) Notas.Add(new NotaItemVm(n));
            NotaSelecionada = Notas.FirstOrDefault(n => n.Id == selecionada);

            var pendentes = notas.Any(n => n.Status is StatusNota.NaFila or StatusNota.Transmitindo);
            if (pendentes && !_timer.IsEnabled) _timer.Start();
            if (!pendentes && _timer.IsEnabled) _timer.Stop();
        }
        catch (Exception)
        {
            _timer.Stop();
        }
    }

    private static void Aviso(string msg) =>
        MessageBox.Show(msg, "Notas fiscais", MessageBoxButton.OK, MessageBoxImage.Warning);

    private static void Erro(Exception ex) => Aviso(ex.Message);
}
