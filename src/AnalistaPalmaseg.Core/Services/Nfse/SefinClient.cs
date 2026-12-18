using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using AnalistaPalmaseg.Core.Models;

namespace AnalistaPalmaseg.Core.Services.Nfse;

public record ErroSefin(string Codigo, string Descricao, string? Complemento)
{
    public override string ToString() =>
        string.IsNullOrWhiteSpace(Complemento) ? $"{Codigo} · {Descricao}" : $"{Codigo} · {Descricao} ({Complemento})";
}

public enum ResultadoSefin
{
    /// <summary>Documento aceito (NFS-e gerada ou evento registrado).</summary>
    Sucesso,
    /// <summary>Recusado pelas regras de negócio: corrigir e reenviar.</summary>
    Rejeitado,
    /// <summary>Falha de rede, timeout ou erro 5xx/429: pode tentar de novo.</summary>
    Transitorio,
    /// <summary>Não encontrado (consulta).</summary>
    NaoEncontrado,
}

public record RespostaEmissao(
    ResultadoSefin Resultado,
    string? ChaveAcesso = null,
    string? XmlNfse = null,
    IReadOnlyList<ErroSefin>? Erros = null,
    IReadOnlyList<ErroSefin>? Alertas = null,
    string? Mensagem = null);

public record RespostaEvento(
    ResultadoSefin Resultado,
    string? XmlEvento = null,
    IReadOnlyList<ErroSefin>? Erros = null,
    string? Mensagem = null);

/// <summary>Resultado do teste de conexão: <c>Ok</c> quando a Sefin aceitou o certificado e respondeu.</summary>
public record TesteConexaoSefin(bool Ok, string Titulo, string Detalhe, string Url, int? StatusHttp, long Milissegundos);

/// <summary>Dados lidos do XML da NFS-e autorizada.</summary>
public record DadosNfse(string? Numero, DateTimeOffset? DataProcessamento);

/// <summary>
/// Cliente da API da Sefin Nacional (NFS-e) com autenticação mútua TLS pelo certificado A1.
/// Produção restrita (homologação) e produção têm hosts diferentes.
/// </summary>
public class SefinClient
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Func<X509Certificate2, HttpMessageHandler> _criarHandler;

    public SefinClient() : this(CriarHandlerPadrao) { }

    /// <summary>Permite injetar o handler (testes).</summary>
    public SefinClient(Func<X509Certificate2, HttpMessageHandler> criarHandler) => _criarHandler = criarHandler;

    public static Uri UrlSefin(AmbienteNfse ambiente) => new(ambiente == AmbienteNfse.Producao
        ? "https://sefin.nfse.gov.br/SefinNacional/"
        : "https://sefin.producaorestrita.nfse.gov.br/SefinNacional/");

    public static Uri UrlAdn(AmbienteNfse ambiente) => new(ambiente == AmbienteNfse.Producao
        ? "https://adn.nfse.gov.br/"
        : "https://adn.producaorestrita.nfse.gov.br/");

    /// <summary>Link de consulta pública da NFS-e (portal nacional).</summary>
    public static string UrlConsultaPublica(string chaveAcesso) =>
        $"https://www.nfse.gov.br/ConsultaPublica/?tpc=1&chave={chaveAcesso}";

    // ── Emissão ───────────────────────────────────────────────────────

    public async Task<RespostaEmissao> EmitirAsync(string xmlDpsAssinado, AmbienteNfse ambiente,
        X509Certificate2 certificado, CancellationToken ct = default)
    {
        using var http = CriarHttp(certificado, UrlSefin(ambiente));
        try
        {
            using var resp = await http.PostAsJsonAsync("nfse",
                new { dpsXmlGZipB64 = AssinaturaXml.GzipBase64(xmlDpsAssinado) }, Json, ct);
            var corpo = await resp.Content.ReadAsStringAsync(ct);

            if (resp.IsSuccessStatusCode)
            {
                var ok = Desserializar<RetornoEmissao>(corpo);
                if (ok?.NfseXmlGZipB64 is null)
                    return new RespostaEmissao(ResultadoSefin.Transitorio, Mensagem: "Resposta da Sefin sem o XML da NFS-e.");
                return new RespostaEmissao(ResultadoSefin.Sucesso,
                    ok.ChaveAcesso, AssinaturaXml.DeGzipBase64(ok.NfseXmlGZipB64), Alertas: Mapear(ok.Alertas));
            }

            if (EhTransitorio(resp.StatusCode))
                return new RespostaEmissao(ResultadoSefin.Transitorio, Mensagem: $"HTTP {(int)resp.StatusCode}: {Resumir(corpo)}");

            var erro = Desserializar<RetornoErro>(corpo);
            var erros = Mapear(erro?.Erros);
            return new RespostaEmissao(ResultadoSefin.Rejeitado, Erros: erros,
                Mensagem: erros.Count > 0 ? string.Join("; ", erros) : $"HTTP {(int)resp.StatusCode}: {Resumir(corpo)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new RespostaEmissao(ResultadoSefin.Transitorio, Mensagem: ex.Message);
        }
    }

    // ── Teste de conexão ──────────────────────────────────────────────

    /// <summary>
    /// Consulta uma DPS que não existe: se a Sefin responde "não encontrada", o certificado foi aceito na
    /// conexão (TLS mútuo) e o caminho até a Sefin funciona. Não emite nem grava nada.
    /// </summary>
    public async Task<TesteConexaoSefin> TestarConexaoAsync(string idDpsInexistente, AmbienteNfse ambiente,
        X509Certificate2 certificado, CancellationToken ct = default)
    {
        var url = new Uri(UrlSefin(ambiente), $"dps/{IdDpsNaUrl(idDpsInexistente)}").ToString();
        var relogio = System.Diagnostics.Stopwatch.StartNew();
        using var http = CriarHttp(certificado, UrlSefin(ambiente));
        try
        {
            using var resp = await http.GetAsync($"dps/{IdDpsNaUrl(idDpsInexistente)}", ct);
            var corpo = await resp.Content.ReadAsStringAsync(ct);
            var ms = relogio.ElapsedMilliseconds;
            var status = (int)resp.StatusCode;
            if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NotFound)
                return new(true, "Conexão com a Sefin OK",
                    $"A Sefin aceitou o certificado e respondeu em {ms} ms" +
                    (resp.StatusCode == HttpStatusCode.NotFound ? " (a DPS de teste não existe, como esperado)" : "") +
                    ". Nada foi emitido.", url, status, ms);
            return resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new(false, "A Sefin recusou o certificado",
                    $"HTTP {status}. Confira se o certificado é e-CNPJ A1 ICP-Brasil do próprio emissor e está dentro da validade. " +
                    Resumir(corpo), url, status, ms),
                _ when status >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests => new(false, "A Sefin está indisponível",
                    $"HTTP {status}. O certificado chegou até a Sefin, mas ela não atendeu agora. Tente de novo em alguns minutos. " +
                    Resumir(corpo), url, status, ms),
                _ => new(true, "Conexão com a Sefin OK (resposta inesperada)",
                    $"O certificado foi aceito, mas a consulta de teste voltou HTTP {status}: {Resumir(corpo)}", url, status, ms),
            };
        }
        catch (HttpRequestException ex) when (Interna<System.Security.Authentication.AuthenticationException>(ex) is { } tls)
        {
            return new(false, "Falha na conexão segura (TLS) com a Sefin",
                "O certificado não foi aceito na conexão ou este computador não confia no certificado do servidor da Sefin " +
                $"(cadeia ICP-Brasil). Detalhe: {tls.Message}", url, null, relogio.ElapsedMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            return new(false, "Sem conexão com a Sefin",
                $"Não foi possível chegar ao servidor (internet, proxy ou firewall). Detalhe: {ex.Message}", url, null, relogio.ElapsedMilliseconds);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, "A Sefin não respondeu a tempo",
                "Passaram 60 segundos sem resposta. Tente de novo; se repetir, confira proxy e firewall.", url, null, relogio.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Na URL de consulta (GET dps/{id}) a Sefin quer só os 42 números do Id, sem o prefixo "DPS"
    /// (com o prefixo responde E2400 "O ID da DPS deve conter 42 números"). No XML o Id continua com "DPS".
    /// </summary>
    public static string IdDpsNaUrl(string idDps) =>
        idDps.StartsWith("DPS", StringComparison.OrdinalIgnoreCase) ? idDps[3..] : idDps;

    private static T? Interna<T>(Exception ex) where T : Exception
    {
        for (var e = (Exception?)ex; e is not null; e = e.InnerException)
            if (e is T t) return t;
        return null;
    }

    // ── Consultas ─────────────────────────────────────────────────────

    /// <summary>Consulta a chave de acesso gerada para uma DPS (evita emitir em dobro após timeout).</summary>
    public async Task<(ResultadoSefin Resultado, string? ChaveAcesso, string? Mensagem)> ConsultarDpsAsync(
        string idDps, AmbienteNfse ambiente, X509Certificate2 certificado, CancellationToken ct = default)
    {
        using var http = CriarHttp(certificado, UrlSefin(ambiente));
        try
        {
            using var resp = await http.GetAsync($"dps/{IdDpsNaUrl(idDps)}", ct);
            var corpo = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return (ResultadoSefin.NaoEncontrado, null, null);
            if (resp.IsSuccessStatusCode)
                return (ResultadoSefin.Sucesso, Desserializar<RetornoEmissao>(corpo)?.ChaveAcesso, null);
            return (EhTransitorio(resp.StatusCode) ? ResultadoSefin.Transitorio : ResultadoSefin.Rejeitado, null,
                $"HTTP {(int)resp.StatusCode}: {Resumir(corpo)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (ResultadoSefin.Transitorio, null, ex.Message);
        }
    }

    public async Task<RespostaEmissao> ConsultarNfseAsync(string chaveAcesso, AmbienteNfse ambiente,
        X509Certificate2 certificado, CancellationToken ct = default)
    {
        using var http = CriarHttp(certificado, UrlSefin(ambiente));
        try
        {
            using var resp = await http.GetAsync($"nfse/{chaveAcesso}", ct);
            var corpo = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return new RespostaEmissao(ResultadoSefin.NaoEncontrado);
            if (resp.IsSuccessStatusCode && Desserializar<RetornoEmissao>(corpo) is { NfseXmlGZipB64: { } gz })
                return new RespostaEmissao(ResultadoSefin.Sucesso, chaveAcesso, AssinaturaXml.DeGzipBase64(gz));
            return new RespostaEmissao(EhTransitorio(resp.StatusCode) ? ResultadoSefin.Transitorio : ResultadoSefin.Rejeitado,
                Mensagem: $"HTTP {(int)resp.StatusCode}: {Resumir(corpo)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new RespostaEmissao(ResultadoSefin.Transitorio, Mensagem: ex.Message);
        }
    }

    // ── Eventos ───────────────────────────────────────────────────────

    public async Task<RespostaEvento> RegistrarEventoAsync(string chaveAcesso, string xmlPedidoAssinado,
        AmbienteNfse ambiente, X509Certificate2 certificado, CancellationToken ct = default)
    {
        using var http = CriarHttp(certificado, UrlSefin(ambiente));
        try
        {
            using var resp = await http.PostAsJsonAsync($"nfse/{chaveAcesso}/eventos",
                new { pedidoRegistroEventoXmlGZipB64 = AssinaturaXml.GzipBase64(xmlPedidoAssinado) }, Json, ct);
            var corpo = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode)
            {
                var ok = Desserializar<RetornoEvento>(corpo);
                return new RespostaEvento(ResultadoSefin.Sucesso,
                    ok?.EventoXmlGZipB64 is { } gz ? AssinaturaXml.DeGzipBase64(gz) : null);
            }
            if (EhTransitorio(resp.StatusCode))
                return new RespostaEvento(ResultadoSefin.Transitorio, Mensagem: $"HTTP {(int)resp.StatusCode}: {Resumir(corpo)}");
            var erros = Mapear(Desserializar<RetornoErro>(corpo)?.Erros);
            return new RespostaEvento(ResultadoSefin.Rejeitado, Erros: erros,
                Mensagem: erros.Count > 0 ? string.Join("; ", erros) : $"HTTP {(int)resp.StatusCode}: {Resumir(corpo)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new RespostaEvento(ResultadoSefin.Transitorio, Mensagem: ex.Message);
        }
    }

    // ── DANFSe ────────────────────────────────────────────────────────

    /// <summary>Baixa o DANFSe oficial (PDF com QR Code) gerado pelo Ambiente de Dados Nacional.</summary>
    public async Task<(byte[]? Pdf, string? Mensagem)> BaixarDanfseAsync(string chaveAcesso, AmbienteNfse ambiente,
        X509Certificate2 certificado, CancellationToken ct = default)
    {
        using var http = CriarHttp(certificado, UrlAdn(ambiente));
        try
        {
            using var resp = await http.GetAsync($"danfse/{chaveAcesso}", ct);
            if (!resp.IsSuccessStatusCode)
                return (null, $"HTTP {(int)resp.StatusCode}: {Resumir(await resp.Content.ReadAsStringAsync(ct))}");
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length > 4 && bytes[0] == '%' && bytes[1] == 'P' && bytes[2] == 'D' && bytes[3] == 'F'
                ? (bytes, null)
                : (null, "O ADN não devolveu um PDF.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (null, ex.Message);
        }
    }

    // ── XML da NFS-e ──────────────────────────────────────────────────

    public static DadosNfse LerDadosNfse(string xmlNfse)
    {
        var doc = new XmlDocument();
        doc.LoadXml(xmlNfse);
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("n", DpsXmlBuilder.Namespace);
        var numero = doc.SelectSingleNode("//n:infNFSe/n:nNFSe", ns)?.InnerText;
        var dhProc = doc.SelectSingleNode("//n:infNFSe/n:dhProc", ns)?.InnerText;
        return new DadosNfse(numero, DateTimeOffset.TryParse(dhProc, out var d) ? d : null);
    }

    // ── Infra ─────────────────────────────────────────────────────────

    private HttpClient CriarHttp(X509Certificate2 certificado, Uri baseAddress) =>
        new(_criarHandler(certificado), disposeHandler: true)
        {
            BaseAddress = baseAddress,
            Timeout = TimeSpan.FromSeconds(60),
        };

    private static HttpMessageHandler CriarHandlerPadrao(X509Certificate2 certificado)
    {
        var handler = new HttpClientHandler
        {
            ClientCertificateOptions = ClientCertificateOption.Manual,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
        };
        handler.ClientCertificates.Add(certificado);
        return handler;
    }

    private static bool EhTransitorio(HttpStatusCode code) =>
        (int)code >= 500 || code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    private static T? Desserializar<T>(string corpo) where T : class
    {
        if (string.IsNullOrWhiteSpace(corpo)) return null;
        try { return JsonSerializer.Deserialize<T>(corpo, Json); }
        catch (JsonException) { return null; }
    }

    private static List<ErroSefin> Mapear(List<MensagemSefin>? lista) =>
        lista?.Select(m => new ErroSefin(m.Codigo ?? "?", m.Descricao ?? m.Mensagem ?? string.Empty, m.Complemento)).ToList() ?? [];

    private static string Resumir(string corpo) => corpo.Length <= 500 ? corpo : corpo[..500] + "…";

    private sealed class RetornoEmissao
    {
        public string? ChaveAcesso { get; set; }
        public string? IdDps { get; set; }
        public string? NfseXmlGZipB64 { get; set; }
        public List<MensagemSefin>? Alertas { get; set; }
    }

    private sealed class RetornoEvento
    {
        public string? EventoXmlGZipB64 { get; set; }
    }

    private sealed class RetornoErro
    {
        public List<MensagemSefin>? Erros { get; set; }
    }

    private sealed class MensagemSefin
    {
        public string? Codigo { get; set; }
        public string? Descricao { get; set; }
        public string? Mensagem { get; set; }
        public string? Complemento { get; set; }
    }
}
