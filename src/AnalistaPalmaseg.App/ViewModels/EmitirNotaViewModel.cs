using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using System.Xml;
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
    public DateTime? Autorizacao => Nota.DataAutorizacao;
    public DateTime? RecebidaEm => Nota.RecebidoEm;
    public string Servico => Nota.Servico?.Nome ?? "";
    public decimal Iss => Nota.ValorIss;
    public bool IssRetido => Nota.IssRetido;
    public string IssRetidoTexto => Nota.IssRetido ? "Sim" : "Não";
    public decimal Liquido => Nota.ValorLiquido;
    public string? EmitidaPor => Nota.EmitidaPor;

    public string StatusTexto => NotaAcoes.TextoStatus(Nota);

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
    private Task _carregandoEmissor = Task.CompletedTask;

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

    public bool PodeCancelar => NotaSelecionada is { Status: StatusNota.Autorizada } n && _sessao.Nfse.Pode(n.Nota.EmissorId, AcaoNfse.Cancelar);
    public bool PodeSubstituir => PodeCancelar;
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
            var ativos = await _emissorService.GetTodosAsync(somenteAtivos: true);
            foreach (var e in _sessao.Nfse.Filtrar(ativos, AcaoNfse.Emitir)) Emissores.Add(e);
            EmissorSelecionado = Emissores.FirstOrDefault(e => e.Id == atual) ?? Emissores.FirstOrDefault();
            if (EmissorSelecionado is null)
                AvisoBloqueio = ativos.Count == 0
                    ? "Nenhum emissor ativo. Um administrador precisa cadastrar o CNPJ em Notas fiscais › Configuração."
                    : "Você não tem permissão para emitir notas. Peça a um administrador em Notas fiscais › Configuração › Acessos.";
            await CarregarTomadoresAsync();
            await AtualizarNotasAsync();
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    partial void OnEmissorSelecionadoChanged(EmissorNfse? value)
    {
        Homologacao = value?.Ambiente == AmbienteNfse.Homologacao;
        _carregandoEmissor = CarregarEmissorAsync();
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
            _sessao.Nfse.Exigir(EmissorSelecionado.Id, _substituir is null ? AcaoNfse.Emitir : AcaoNfse.Cancelar);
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
    private async Task CorrigirAsync()
    {
        if (NotaSelecionada is { } item && PodeCorrigir) await IniciarCorrecaoAsync(item.Id);
    }

    [RelayCommand]
    private async Task SubstituirAsync()
    {
        if (NotaSelecionada is { } item && PodeSubstituir) await IniciarSubstituicaoAsync(item.Id);
    }

    /// <summary>Abre o formulário em modo "corrigir e reenviar" (nota rejeitada), com o mesmo nº de DPS.</summary>
    public async Task IniciarCorrecaoAsync(int notaId)
    {
        var nota = await _notaService.GetAsync(notaId);
        if (nota is null || nota.Status is not (StatusNota.Rejeitada or StatusNota.Erro)) return;
        await CarregarNoFormularioAsync(nota);
        _notaCorrigirId = nota.Id;
        _substituir = null;
        EmModoEspecial = true;
        var explicacao = MensagensSefin.Explicar(nota.CodigoRejeicao, nota.MensagemRejeicao);
        ModoTexto = $"Corrigindo a DPS {nota.SerieDps}-{nota.NumeroDps}: {explicacao.Mensagem}"
                    + (explicacao.Dica is null ? "" : $" → {explicacao.Dica}");
        TextoBotaoEmitir = "CORRIGIR E REENVIAR";
    }

    /// <summary>Pede o motivo e abre o formulário para emitir a substituta de uma nota autorizada.</summary>
    public async Task IniciarSubstituicaoAsync(int notaId)
    {
        var nota = await _notaService.GetAsync(notaId);
        if (nota is null || nota.Status != StatusNota.Autorizada) return;
        if (NotaAcoes.PedirMotivoSubstituicao(nota) is not { } motivo) return;
        await CarregarNoFormularioAsync(nota);
        _notaCorrigirId = null;
        _substituir = (nota.Id, motivo.Codigo, motivo.Motivo);
        EmModoEspecial = true;
        ModoTexto = $"Substituindo a NFS-e {nota.NumeroNfse}: ajuste os dados e emita a substituta";
        TextoBotaoEmitir = "EMITIR SUBSTITUTA";
    }

    private async Task CarregarNoFormularioAsync(NotaFiscalServico n)
    {
        EmModoEspecial = true; // evita que a troca de serviço sobrescreva descrição/ISS retido
        if (EmissorSelecionado?.Id != n.EmissorId)
        {
            EmissorSelecionado = Emissores.FirstOrDefault(e => e.Id == n.EmissorId) ?? EmissorSelecionado;
            await _carregandoEmissor;
        }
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
        try
        {
            _sessao.Nfse.Exigir(item.Nota.EmissorId, AcaoNfse.Cancelar);
            await NotaAcoes.CancelarAsync(_notaService, item.Nota, _sessao.NomeUsuario);
            await AtualizarNotasAsync();
        }
        catch (Exception ex) { Erro(ex); }
    }

    // ── Documentos ────────────────────────────────────────────────────

    [RelayCommand]
    private async Task AbrirDanfseAsync()
    {
        if (NotaSelecionada is not { } item || !TemDocumentos) return;
        IsLoading = true;
        try { await NotaAcoes.AbrirDanfseAsync(_notaService, item.Nota); }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task SalvarXmlAsync(string? qual)
    {
        if (NotaSelecionada is not { } item) return;
        try { await NotaAcoes.SalvarXmlAsync(_notaService, item.Nota, qual); }
        catch (Exception ex) { Erro(ex); }
    }

    [RelayCommand]
    private void ConsultaPublica()
    {
        if (NotaSelecionada is { } item) NotaAcoes.ConsultaPublica(item.Nota);
    }

    [RelayCommand]
    private void CopiarChave()
    {
        if (NotaSelecionada is { } item) NotaAcoes.CopiarChave(item.Nota);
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

            // Endereço do tomador: a Sefin o exige quando o ISS é retido (E0237). Só completa campos vazios do cadastro.
            string? Toma(string caminho) => Valor("//*[local-name()='toma']/" +
                string.Join("/", caminho.Split('/').Select(p => $"*[local-name()='{p}']")));
            var cMun = Toma("end/endNac/cMun");
            var tomador = await _cadastroService.GarantirTomadorAsync(new Tomador
            {
                Documento = doc_, Nome = nome ?? doc_,
                Cep = Toma("end/endNac/CEP"), CodigoMunicipioIbge = cMun, Uf = GeradorDanfse.Uf(cMun),
                Logradouro = Toma("end/xLgr"), Numero = Toma("end/nro"), Complemento = Toma("end/xCpl"), Bairro = Toma("end/xBairro"),
                Telefone = Toma("fone"), Email = Toma("email"),
            });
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

    private static void Aviso(string msg) => NotaAcoes.Aviso(msg);

    private static void Erro(Exception ex) => Aviso(ex.Message);
}
