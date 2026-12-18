using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Sinal para acordar o worker logo após enfileirar (sem esperar o próximo ciclo).</summary>
public class NfseFilaSinal
{
    private readonly SemaphoreSlim _semaforo = new(0, 1);

    public void Avisar()
    {
        if (_semaforo.CurrentCount == 0)
        {
            try { _semaforo.Release(); } catch (SemaphoreFullException) { }
        }
    }

    public Task<bool> EsperarAsync(TimeSpan timeout, CancellationToken ct) => _semaforo.WaitAsync(timeout, ct);
}

/// <summary>
/// Processa a fila de NFS-e (e a de webhooks) em segundo plano. Pode rodar em várias estações ao mesmo tempo:
/// cada nota é reservada com FOR UPDATE SKIP LOCKED, então nenhuma é transmitida duas vezes.
/// </summary>
public class NfseFilaWorker(IServiceScopeFactory scopeFactory, NfseOptions options, NfseFilaSinal sinal) : BackgroundService
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IntervaloRecuperacao = TimeSpan.FromMinutes(1);

    /// <summary>Último erro de infraestrutura do worker (banco fora, etc.), para diagnóstico na tela.</summary>
    public static string? UltimoErro { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.ProcessarFila) return;

        // Dá tempo do app aplicar as migrações na inicialização.
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        var ultimaRecuperacao = DateTime.MinValue;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var notas = scope.ServiceProvider.GetRequiredService<NotaFiscalService>();

                if (DateTime.Now - ultimaRecuperacao > IntervaloRecuperacao)
                {
                    await notas.RecuperarTravadasAsync(stoppingToken);
                    ultimaRecuperacao = DateTime.Now;
                }

                while (!stoppingToken.IsCancellationRequested && await notas.ProcessarProximaAsync(stoppingToken)) { }

                // Avisos (webhooks) gerados pelas notas acima e pelas outras estações.
                var webhooks = scope.ServiceProvider.GetService<WebhookNfseService>();
                if (webhooks is not null)
                    for (var i = 0; i < 50 && !stoppingToken.IsCancellationRequested && await webhooks.ProcessarProximaAsync(stoppingToken); i++) { }
                UltimoErro = null;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                UltimoErro = ex.Message;
            }

            try { await sinal.EsperarAsync(Intervalo, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
