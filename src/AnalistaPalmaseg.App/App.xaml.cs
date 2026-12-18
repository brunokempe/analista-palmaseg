using System.IO;
using System.Windows;
using AnalistaPalmaseg.App.ViewModels;
using AnalistaPalmaseg.App.Views;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Services;
using AnalistaPalmaseg.Core.Services.Nfse;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AnalistaPalmaseg.App;

public partial class App : Application
{
    private IHost? _host;

    /// <summary>Provedor de serviços da aplicação (para controles criados em XAML).</summary>
    public IServiceProvider? Services => _host?.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // Força cultura pt-BR para que StringFormat=C2 exiba R$
        var culture = new System.Globalization.CultureInfo("pt-BR");
        System.Threading.Thread.CurrentThread.CurrentCulture = culture;
        System.Threading.Thread.CurrentThread.CurrentUICulture = culture;
        System.Windows.FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(System.Windows.FrameworkElement),
            new System.Windows.FrameworkPropertyMetadata(
                System.Windows.Markup.XmlLanguage.GetLanguage(culture.IetfLanguageTag)));

        // Evita que o app feche automaticamente enquanto a janela de login está aberta
        // (ShutdownMode padrão OnLastWindowClose dispara quando o dialog fecha)
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                var connectionString = context.Configuration.GetConnectionString("Default")
                    ?? throw new InvalidOperationException(
                        "Connection string \"Default\" não encontrada em appsettings.json.");

                services.AddDbContextFactory<AppDbContext>(opts =>
                    opts.UseNpgsql(connectionString));

                services.AddSingleton<SessaoService>();

                // NFS-e
                var nfseOptions = context.Configuration.GetSection("Nfse").Get<NfseOptions>() ?? new NfseOptions();
                services.AddSingleton(nfseOptions);
                services.AddSingleton<ProtetorSegredos>();
                services.AddTransient<EmissorNfseService>();
                services.AddTransient<CadastroNfseService>();
                services.AddSingleton<ValidadorSchemaNfse>();
                services.AddSingleton<SefinClient>();
                services.AddSingleton<NfseFilaSinal>();
                services.AddTransient<NotaFiscalService>();
                services.AddTransient<ConsultaNfseService>();
                services.AddSingleton<IExtratorExtrato, ExtratorExtratoOpenRouter>();
                services.AddTransient<ImportacaoExtratoService>();
                services.AddTransient<AcessoNfseService>();
                services.AddTransient<AuditoriaNfseService>();
                services.AddTransient<PacoteContadorService>();
                services.AddSingleton(new WebhookEnviador());
                services.AddTransient<WebhookNfseService>();
                services.AddTransient<ChaveApiNfseService>();
                services.AddTransient<ApiNfseService>();
                services.AddTransient<RecebimentoNfseService>();
                services.AddSingleton<IClienteAssistenteNfse, ClienteAssistenteNfseOpenRouter>();
                services.AddTransient<FerramentasAssistenteNfse>();
                services.AddTransient<AssistenteNfseService>();
                services.AddHostedService<NfseFilaWorker>();

                services.AddTransient<DatabaseInitializer>();
                services.AddTransient<ImportacaoService>();
                services.AddTransient<RelatorioService>();
                services.AddTransient<ApoliceService>();
                services.AddTransient<SeguroNovoService>();
                services.AddTransient<UsuarioService>();
                services.AddTransient<RelatorioRenovacaoService>();
                services.AddTransient<FolhaAmarelaService>();
                services.AddTransient<AnexoService>();
                services.AddTransient<MetaService>();
                services.AddTransient<ClienteService>();
                services.AddTransient<LeadService>();
                services.AddTransient<DistribuicaoReferenciaService>();
                services.AddTransient<PastaProdutorService>();
                services.AddTransient<FavoritoMenuService>();

                services.AddTransient<LoginViewModel>();
                services.AddTransient<LoginWindow>();

                services.AddTransient<InicioViewModel>();
                services.AddTransient<DashboardViewModel>();
                services.AddTransient<RenovacoesViewModel>();
                services.AddTransient<NovosNegociosViewModel>();
                services.AddTransient<PendentesViewModel>();
                services.AddTransient<RetencaoViewModel>();
                services.AddTransient<ComparacaoViewModel>();
                services.AddTransient<ResultadosViewModel>();
                services.AddTransient<ApolicesDashboardViewModel>();
                services.AddTransient<FuncionariosDashboardViewModel>();
                services.AddTransient<GerenciarUsuariosViewModel>();
                services.AddTransient<AcompanhamentoRenovacoesViewModel>();
                services.AddTransient<GerenciadorRenovacoesViewModel>();
                services.AddTransient<GerenciadorCotacoesViewModel>();
                services.AddTransient<EmissaoDashboardViewModel>();
                services.AddTransient<SeguroNovosViewModel>();
                services.AddTransient<RelatorioEmissaoViewModel>();
                services.AddTransient<DefinicoesMetasViewModel>();
                services.AddTransient<DashboardMetasViewModel>();
                services.AddTransient<ControleBoletosViewModel>();
                services.AddTransient<ClientesViewModel>();
                services.AddTransient<LeadsViewModel>();
                services.AddTransient<EmitirNotaViewModel>();
                services.AddTransient<NotasNfseViewModel>();
                services.AddTransient<ImportarExtratoViewModel>();
                services.AddTransient<RecebimentosNfseViewModel>();
                services.AddTransient<AssistenteNfseViewModel>();
                services.AddTransient<AcessosNfseViewModel>();
                services.AddTransient<AuditoriaNfseViewModel>();
                services.AddTransient<IntegracoesNfseViewModel>();
                services.AddTransient<PainelNfseViewModel>();
                services.AddTransient<NfseConfiguracaoViewModel>();
                services.AddTransient<DistribuicaoProdutorViewModel>();
                services.AddTransient<PastasProdutorViewModel>();
                services.AddTransient<MainViewModel>();
                services.AddTransient<MainWindow>();
            })
            .Build();

        await _host.StartAsync();

        var initializer = _host.Services.GetRequiredService<DatabaseInitializer>();
        initializer.Initialize();

        var loginWindow = _host.Services.GetRequiredService<LoginWindow>();
        if (loginWindow.ShowDialog() != true)
        {
            Shutdown();
            return;
        }

        // Permissões nas notas fiscais (colaboradores e externos; administrador já pode tudo).
        var sessao = _host.Services.GetRequiredService<SessaoService>();
        if (!sessao.IsAdmin)
            sessao.Nfse = await _host.Services.GetRequiredService<AcessoNfseService>().CarregarAsync(sessao.UsuarioAtual);
        if (sessao.IsExterno && !sessao.Nfse.PodeEmAlgum(AcaoNfse.Ver))
        {
            MessageBox.Show("Seu acesso às notas fiscais não está liberado ou venceu. Fale com o administrador da corretora.",
                "Acesso", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var mainWindow = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;

        RegisterDataTemplates();

        var mainVm = (MainViewModel)mainWindow.DataContext;
        if (sessao.IsExterno)
        {
            // Terceiro não carrega nada da carteira da corretora.
            await mainVm.IniciarComoExternoAsync();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();
            return;
        }
        await mainVm.InicioVm.CarregarAsync();
        await mainVm.DashboardVm.CarregarAsync();
        await mainVm.RenovacoesVm.CarregarAsync();
        await mainVm.NovosNegociosVm.CarregarAsync();
        await mainVm.PendentesVm.CarregarAsync();
        await mainVm.RetencaoVm.CarregarAsync();
        await mainVm.ComparacaoVm.CarregarAsync();
        await mainVm.ResultadosVm.CarregarAsync();
        await mainVm.FuncionariosDashboardVm.CarregarAsync();
        await mainVm.CarregarFavoritosAsync();

        // Agora que a janela principal está aberta, usa o modo padrão
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        LogException(e.Exception);
        MessageBox.Show(
            $"Ocorreu um erro inesperado e a operação foi cancelada.\n\nDetalhes: {e.Exception.Message}",
            "Erro inesperado", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogException(ex);
    }

    private void OnUnobservedTaskException(object? sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
    {
        LogException(e.Exception);
        e.SetObserved();
    }

    private static void LogException(Exception ex)
    {
        try
        {
            var logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "erros.log");
            var linha = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n";
            File.AppendAllText(logPath, linha);
        }
        catch
        {
            // Se nem o log funcionar, não há mais nada a fazer — evita mascarar a exceção original.
        }
    }

    private static void RegisterDataTemplates()
    {
        var resources = Current.Resources;

        void Add<TViewModel, TView>() where TView : new()
        {
            var t = new DataTemplate(typeof(TViewModel));
            t.VisualTree = new FrameworkElementFactory(typeof(TView));
            resources.Add(new DataTemplateKey(typeof(TViewModel)), t);
        }

        Add<InicioViewModel, InicioView>();
        Add<DashboardViewModel, DashboardView>();
        Add<RenovacoesViewModel, RenovacoesView>();
        Add<NovosNegociosViewModel, NovosNegociosView>();
        Add<PendentesViewModel, PendentesView>();
        Add<RetencaoViewModel, RetencaoView>();
        Add<ComparacaoViewModel, ComparacaoView>();
        Add<ResultadosViewModel, ResultadosView>();
        Add<ApolicesDashboardViewModel, ApolicesDashboardView>();
        Add<FuncionariosDashboardViewModel, FuncionariosDashboardView>();
        Add<GerenciarUsuariosViewModel, GerenciarUsuariosView>();
        Add<AcompanhamentoRenovacoesViewModel, AcompanhamentoRenovacoesView>();
        Add<GerenciadorRenovacoesViewModel, GerenciadorRenovacoesView>();
        Add<GerenciadorCotacoesViewModel, GerenciadorCotacoesView>();
        Add<EmissaoDashboardViewModel, EmissaoDashboardView>();
        Add<SeguroNovosViewModel, SeguroNovosView>();
        Add<RelatorioEmissaoViewModel, RelatorioEmissaoView>();
        Add<DefinicoesMetasViewModel, DefinicoesMetasView>();
        Add<DashboardMetasViewModel, DashboardMetasView>();
        Add<ControleBoletosViewModel, ControleBoletosView>();
        Add<ClientesViewModel, ClientesView>();
        Add<LeadsViewModel, LeadsView>();
        Add<EmitirNotaViewModel, EmitirNotaView>();
        Add<NotasNfseViewModel, NotasNfseView>();
        Add<ImportarExtratoViewModel, ImportarExtratoView>();
        Add<RecebimentosNfseViewModel, RecebimentosNfseView>();
        Add<AssistenteNfseViewModel, AssistenteNfseView>();
        Add<PainelNfseViewModel, PainelNfseView>();
        Add<NfseConfiguracaoViewModel, NfseConfiguracaoView>();
        Add<DistribuicaoProdutorViewModel, DistribuicaoProdutorView>();
        Add<PastasProdutorViewModel, PastasProdutorView>();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        base.OnExit(e);
    }
}
