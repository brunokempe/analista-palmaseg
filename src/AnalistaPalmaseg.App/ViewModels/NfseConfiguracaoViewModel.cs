using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AnalistaPalmaseg.App.Views;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using AnalistaPalmaseg.Core.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AnalistaPalmaseg.App.ViewModels;

/// <summary>Notas Fiscais › Configuração (admin): emissores, certificado A1, alíquotas, serviços e tomadores.</summary>
public partial class NfseConfiguracaoViewModel(
    EmissorNfseService emissorService,
    CadastroNfseService cadastroService,
    AcessosNfseViewModel acessos,
    AuditoriaNfseViewModel auditoria,
    IntegracoesNfseViewModel integracoes,
    NotaFiscalService notaService,
    SessaoService sessao) : ObservableObject
{
    public IntegracoesNfseViewModel Integracoes { get; } = integracoes;
    public AcessosNfseViewModel Acessos { get; } = acessos;
    public AuditoriaNfseViewModel Auditoria { get; } = auditoria;

    /// <summary>Quantos CNPJs ativos o plano ainda permite.</summary>
    [ObservableProperty] private string _limiteTexto = string.Empty;

    [ObservableProperty] private bool _isLoading;

    public IReadOnlyList<KeyValuePair<AmbienteNfse, string>> Ambientes { get; } =
    [
        new(AmbienteNfse.Homologacao, "Homologação (testes, sem valor fiscal)"),
        new(AmbienteNfse.Producao, "Produção"),
    ];

    public IReadOnlyList<KeyValuePair<OpcaoSimplesNacional, string>> OpcoesSimples { get; } =
    [
        new(OpcaoSimplesNacional.MeEpp, "Optante do Simples (ME/EPP)"),
        new(OpcaoSimplesNacional.Mei, "MEI"),
        new(OpcaoSimplesNacional.NaoOptante, "Não optante"),
    ];

    public IReadOnlyList<int> Meses { get; } = Enumerable.Range(1, 12).ToList();
    public IReadOnlyList<int> Anos { get; } = Enumerable.Range(DateTime.Today.Year - 1, 3).ToList();

    // ── Emissores ─────────────────────────────────────────────────────

    public ObservableCollection<EmissorNfse> Emissores { get; } = [];
    public ObservableCollection<ItemChecklist> Checklist { get; } = [];
    public ObservableCollection<AliquotaMensal> Aliquotas { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TemEmissorSalvo))]
    [NotifyCanExecuteChangedFor(nameof(CarregarCertificadoCommand), nameof(SalvarAliquotaCommand), nameof(TestarConexaoSefinCommand))]
    private EmissorNfse? _emissorSelecionado;

    /// <summary>Resultado do último "Testar conexão com a Sefin" (null: não testado).</summary>
    [ObservableProperty] private TesteConexaoSefin? _testeSefin;
    [ObservableProperty] private bool _testandoSefin;

    /// <summary>Cópia em edição (não mexe na lista até salvar).</summary>
    [ObservableProperty] private EmissorNfse _edit = new();
    [ObservableProperty] private string _editCnpj = string.Empty;
    [ObservableProperty] private string _resumoCertificado = "Nenhum certificado carregado.";

    [ObservableProperty] private int _aliqMes = DateTime.Today.Month;
    [ObservableProperty] private int _aliqAno = DateTime.Today.Year;
    [ObservableProperty] private decimal _aliqIss;
    [ObservableProperty] private decimal _aliqTributos;

    public bool TemEmissorSalvo => EmissorSelecionado is { Id: > 0 };

    public async Task CarregarAsync()
    {
        IsLoading = true;
        try
        {
            var selecionadoId = EmissorSelecionado?.Id;
            Emissores.Clear();
            foreach (var e in await emissorService.GetTodosAsync()) Emissores.Add(e);
            EmissorSelecionado = Emissores.FirstOrDefault(e => e.Id == selecionadoId) ?? Emissores.FirstOrDefault();
            if (EmissorSelecionado is null) NovoEmissor();
            LimiteTexto = $"{Emissores.Count(e => e.Ativo)} de {NfseRegras.LimiteEmissores} CNPJs ativos (limite do plano)";
            await CarregarTomadoresAsync();
            await Acessos.CarregarAsync();
            await Auditoria.CarregarAsync();
            await Integracoes.CarregarAsync();
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    partial void OnEmissorSelecionadoChanged(EmissorNfse? value)
    {
        if (value is null) return;
        Edit = Clonar(value);
        EditCnpj = DocumentoFiscal.Formatar(value.Cnpj);
        TesteSefin = null;
        ResumoCertificado = value.Certificado is { } c
            ? $"{c.Titular} · CNPJ {DocumentoFiscal.Formatar(c.CnpjCertificado)} · válido até {c.ValidoAte:dd/MM/yyyy}"
            : "Nenhum certificado carregado.";
        _ = CarregarDetalhesEmissorAsync();
    }

    private async Task CarregarDetalhesEmissorAsync()
    {
        Checklist.Clear();
        Aliquotas.Clear();
        Servicos.Clear();
        if (EmissorSelecionado is not { Id: > 0 } emissor) return;
        try
        {
            foreach (var i in (await emissorService.GetChecklistAsync(emissor.Id, DateTime.Today)).Itens) Checklist.Add(i);
            foreach (var a in await emissorService.GetAliquotasAsync(emissor.Id)) Aliquotas.Add(a);
            foreach (var s in await cadastroService.GetServicosAsync(emissor.Id)) Servicos.Add(s);
            NovoServico();
            PreencherAliquota();
        }
        catch (Exception ex) { Erro(ex); }
    }

    [RelayCommand]
    private void NovoEmissor()
    {
        EmissorSelecionado = null;
        Edit = new EmissorNfse();
        EditCnpj = string.Empty;
        ResumoCertificado = "Salve o emissor para carregar o certificado.";
        Checklist.Clear();
        Aliquotas.Clear();
        Servicos.Clear();
    }

    [RelayCommand]
    private async Task SalvarEmissorAsync()
    {
        IsLoading = true;
        try
        {
            var e = Clonar(Edit);
            e.Cnpj = EditCnpj;
            var salvo = await emissorService.SalvarAsync(e, sessao.NomeUsuario);
            await CarregarAsync();
            EmissorSelecionado = Emissores.FirstOrDefault(x => x.Id == salvo.Id);
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(TemEmissorSalvo))]
    private async Task CarregarCertificadoAsync()
    {
        if (EmissorSelecionado is not { Id: > 0 } emissor) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Certificado digital A1",
            Filter = "Certificado A1 (*.pfx;*.p12)|*.pfx;*.p12",
        };
        if (dlg.ShowDialog() != true) return;

        var senhaDlg = new SenhaDialog("Senha do certificado", $"Senha de {Path.GetFileName(dlg.FileName)}:")
        {
            Owner = Application.Current.MainWindow,
        };
        if (senhaDlg.ShowDialog() != true) return;

        IsLoading = true;
        try
        {
            var info = await emissorService.SalvarCertificadoAsync(emissor.Id, await File.ReadAllBytesAsync(dlg.FileName),
                senhaDlg.Senha, sessao.NomeUsuario);
            MessageBox.Show($"Certificado carregado.\n\n{info.Titular}\nVálido até {info.ValidoAte:dd/MM/yyyy}",
                "Certificado A1", MessageBoxButton.OK, MessageBoxImage.Information);
            await CarregarAsync();
        }
        catch (Exception ex) { Erro(ex); }
        finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(TemEmissorSalvo))]
    private async Task TestarConexaoSefinAsync()
    {
        if (EmissorSelecionado is not { Id: > 0 } emissor) return;
        if (emissor.Certificado is null) { Erro(new InvalidOperationException("Carregue o certificado A1 antes de testar.")); return; }
        TestandoSefin = true;
        TesteSefin = null;
        try { TesteSefin = await notaService.TestarConexaoSefinAsync(emissor.Id); }
        catch (Exception ex) { TesteSefin = new TesteConexaoSefin(false, "Não foi possível testar", ex.Message, "", null, 0); }
        finally { TestandoSefin = false; }
    }

    [RelayCommand(CanExecute = nameof(TemEmissorSalvo))]
    private async Task SalvarAliquotaAsync()
    {
        if (EmissorSelecionado is not { Id: > 0 } emissor) return;
        try
        {
            await emissorService.SalvarAliquotaAsync(emissor.Id, AliqAno, AliqMes, AliqIss, AliqTributos, sessao.NomeUsuario);
            await CarregarDetalhesEmissorAsync();
        }
        catch (Exception ex) { Erro(ex); }
    }

    partial void OnAliqMesChanged(int value) => PreencherAliquota();
    partial void OnAliqAnoChanged(int value) => PreencherAliquota();

    private void PreencherAliquota()
    {
        var a = Aliquotas.FirstOrDefault(x => x.Ano == AliqAno && x.Mes == AliqMes);
        AliqIss = a?.AliquotaIss ?? 0m;
        AliqTributos = a?.AliquotaTributosSimples ?? 0m;
    }

    // ── Serviços ──────────────────────────────────────────────────────

    public ObservableCollection<ServicoNfse> Servicos { get; } = [];
    [ObservableProperty] private ServicoNfse? _servicoSelecionado;
    [ObservableProperty] private ServicoNfse _editServico = new();

    partial void OnServicoSelecionadoChanged(ServicoNfse? value)
    {
        if (value is not null) EditServico = Clonar(value);
    }

    [RelayCommand]
    private void NovoServico()
    {
        ServicoSelecionado = null;
        EditServico = new ServicoNfse { EmissorId = EmissorSelecionado?.Id ?? 0 };
    }

    /// <summary>
    /// Preenche o formulário com os dados de corretagem de seguros:
    /// cTribNac 100102 (LC 116/2003, subitem 10.01, desdobro 02) e
    /// NBS 1.0906.11.00 (agenciamento e corretagem de seguros, exceto saúde).
    /// Mantém Id e Ativo do serviço em edição; não salva.
    /// </summary>
    [RelayCommand]
    private void PreencherCorretagemSeguros()
    {
        var atual = EditServico;
        EditServico = new ServicoNfse
        {
            Id = atual.Id,
            EmissorId = EmissorSelecionado?.Id ?? atual.EmissorId,
            Ativo = atual.Ativo,
            Nome = string.IsNullOrWhiteSpace(atual.Nome) ? "Corretagem de Seguros" : atual.Nome,
            CodigoTributacaoNacional = "100102",
            CodigoTributacaoMunicipal = atual.CodigoTributacaoMunicipal,
            CodigoNbs = "109061100",
            DescricaoPadrao = "Comissão de corretagem de seguros referente à intermediação de contratos de seguro " +
                              "junto à seguradora, conforme extrato de comissões da competência.",
            IssRetidoPadrao = false,
        };
    }

    [RelayCommand]
    private async Task SalvarServicoAsync()
    {
        try
        {
            var s = Clonar(EditServico);
            s.EmissorId = EmissorSelecionado?.Id ?? 0;
            var salvo = await cadastroService.SalvarServicoAsync(s);
            await CarregarDetalhesEmissorAsync();
            ServicoSelecionado = Servicos.FirstOrDefault(x => x.Id == salvo.Id);
        }
        catch (Exception ex) { Erro(ex); }
    }

    [RelayCommand]
    private async Task ExcluirServicoAsync()
    {
        if (ServicoSelecionado is null) return;
        if (MessageBox.Show($"Excluir o serviço \"{ServicoSelecionado.Nome}\"?", "Confirmar",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            await cadastroService.ExcluirServicoAsync(ServicoSelecionado.Id);
            await CarregarDetalhesEmissorAsync();
        }
        catch (Exception ex) { Erro(ex); }
    }

    // ── Tomadores ─────────────────────────────────────────────────────

    public ObservableCollection<Tomador> Tomadores { get; } = [];
    [ObservableProperty] private string _buscaTomador = string.Empty;
    [ObservableProperty] private Tomador? _tomadorSelecionado;
    [ObservableProperty] private Tomador _editTomador = new();
    [ObservableProperty] private string _editTomadorDocumento = string.Empty;

    partial void OnTomadorSelecionadoChanged(Tomador? value)
    {
        if (value is null) return;
        EditTomador = Clonar(value);
        EditTomadorDocumento = value.DocumentoFormatado;
    }

    [RelayCommand]
    private async Task CarregarTomadoresAsync()
    {
        try
        {
            Tomadores.Clear();
            foreach (var t in await cadastroService.GetTomadoresAsync(BuscaTomador)) Tomadores.Add(t);
        }
        catch (Exception ex) { Erro(ex); }
    }

    [RelayCommand]
    private void NovoTomador()
    {
        TomadorSelecionado = null;
        EditTomador = new Tomador();
        EditTomadorDocumento = string.Empty;
    }

    [RelayCommand]
    private async Task BuscarTomadorNoClienteAsync()
    {
        try
        {
            var t = await cadastroService.TomadorDoClienteAsync(EditTomadorDocumento);
            if (t is null)
            {
                MessageBox.Show("Nenhum cliente com este CPF/CNPJ no cadastro de Clientes.", "Tomador",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            t.Id = EditTomador.Id;
            EditTomador = t;
        }
        catch (Exception ex) { Erro(ex); }
    }

    [RelayCommand]
    private async Task SalvarTomadorAsync()
    {
        try
        {
            var t = Clonar(EditTomador);
            t.Documento = EditTomadorDocumento;
            var salvo = await cadastroService.SalvarTomadorAsync(t);
            await CarregarTomadoresAsync();
            TomadorSelecionado = Tomadores.FirstOrDefault(x => x.Id == salvo.Id);
        }
        catch (Exception ex) { Erro(ex); }
    }

    [RelayCommand]
    private async Task ExcluirTomadorAsync()
    {
        if (TomadorSelecionado is null) return;
        if (MessageBox.Show($"Excluir o tomador \"{TomadorSelecionado.Nome}\"?", "Confirmar",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            await cadastroService.ExcluirTomadorAsync(TomadorSelecionado.Id);
            NovoTomador();
            await CarregarTomadoresAsync();
        }
        catch (Exception ex) { Erro(ex); }
    }

    // ── Util ──────────────────────────────────────────────────────────

    private static T Clonar<T>(T origem) where T : class, new()
    {
        var copia = new T();
        foreach (var p in typeof(T).GetProperties().Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0))
        {
            // Só valores simples: navegações ficam de fora (evita o EF tentar inserir de novo).
            var tipo = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            if (tipo.IsPrimitive || tipo.IsEnum || tipo == typeof(string) || tipo == typeof(decimal) || tipo == typeof(DateTime))
                p.SetValue(copia, p.GetValue(origem));
        }
        return copia;
    }

    private static void Erro(Exception ex) =>
        MessageBox.Show(ex.Message, "Notas fiscais", MessageBoxButton.OK, MessageBoxImage.Warning);
}
