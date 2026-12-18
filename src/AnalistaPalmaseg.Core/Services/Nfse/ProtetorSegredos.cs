using System.Security.Cryptography;
using System.Text;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Configuração do emissor de NFS-e (seção "Nfse" do appsettings.json).</summary>
public class NfseOptions
{
    /// <summary>
    /// Chave mestra (32 bytes em Base64) usada para cifrar o certificado A1 e sua senha.
    /// Deve ser a mesma em todas as estações que acessam o mesmo banco.
    /// </summary>
    public string? ChaveMestra { get; set; }

    /// <summary>Versão do aplicativo enviada na DPS (verAplic).</summary>
    public string VersaoAplicativo { get; set; } = "Gestor-NFSe-1.0";

    /// <summary>Pasta com os XSD oficiais da NFS-e Nacional (opcional; sem ela a validação por schema é pulada).</summary>
    public string? PastaSchemas { get; set; }

    /// <summary>Liga o processamento da fila nesta estação.</summary>
    public bool ProcessarFila { get; set; } = true;

    /// <summary>
    /// Chave da API do OpenRouter (IA da leitura de extratos e do assistente de notas).
    /// Vazia: usa a variável de ambiente OPENROUTER_API_KEY desta estação.
    /// </summary>
    public string? ChaveApiOpenRouter { get; set; }

    /// <summary>Endereço da API do OpenRouter (compatível com o formato de chat da OpenAI).</summary>
    public string UrlOpenRouter { get; set; } = "https://openrouter.ai/api/v1/";

    /// <summary>
    /// Modelo da leitura de extratos. Os gratuitos terminam em ":free" e têm limite de uso
    /// (20 por minuto; 50 por dia sem créditos comprados).
    /// </summary>
    public string ModeloExtrato { get; set; } = "z-ai/glm-5.3:free";

    /// <summary>Modelo do assistente de NFS-e (precisa aceitar ferramentas / tool calling).</summary>
    public string ModeloAssistente { get; set; } = "z-ai/glm-5.3:free";
}

/// <summary>Cifra segredos (certificado, senha) com AES-256-GCM e a chave mestra da configuração.</summary>
public class ProtetorSegredos(NfseOptions options)
{
    private const int TamanhoNonce = 12;
    private const int TamanhoTag = 16;

    public bool Configurado => TentarObterChave(out _);

    public byte[] Cifrar(byte[] dados)
    {
        var chave = ObterChave();
        var nonce = RandomNumberGenerator.GetBytes(TamanhoNonce);
        var cifrado = new byte[dados.Length];
        var tag = new byte[TamanhoTag];
        using var aes = new AesGcm(chave, TamanhoTag);
        aes.Encrypt(nonce, dados, cifrado, tag);
        return [.. nonce, .. tag, .. cifrado];
    }

    public byte[] Decifrar(byte[] pacote)
    {
        if (pacote.Length < TamanhoNonce + TamanhoTag)
            throw new CryptographicException("Segredo cifrado inválido.");
        var chave = ObterChave();
        var nonce = pacote.AsSpan(0, TamanhoNonce);
        var tag = pacote.AsSpan(TamanhoNonce, TamanhoTag);
        var cifrado = pacote.AsSpan(TamanhoNonce + TamanhoTag);
        var dados = new byte[cifrado.Length];
        using var aes = new AesGcm(chave, TamanhoTag);
        aes.Decrypt(nonce, cifrado, tag, dados);
        return dados;
    }

    public byte[] CifrarTexto(string texto) => Cifrar(Encoding.UTF8.GetBytes(texto));
    public string DecifrarTexto(byte[] pacote) => Encoding.UTF8.GetString(Decifrar(pacote));

    /// <summary>Gera uma chave nova em Base64 (para colocar em Nfse:ChaveMestra).</summary>
    public static string GerarChave() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private byte[] ObterChave() =>
        TentarObterChave(out var chave)
            ? chave
            : throw new InvalidOperationException(
                "Chave mestra da NFS-e não configurada. Informe \"Nfse:ChaveMestra\" (32 bytes em Base64) no appsettings.json.");

    private bool TentarObterChave(out byte[] chave)
    {
        chave = [];
        if (string.IsNullOrWhiteSpace(options.ChaveMestra)) return false;
        try
        {
            chave = Convert.FromBase64String(options.ChaveMestra.Trim());
            return chave.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
