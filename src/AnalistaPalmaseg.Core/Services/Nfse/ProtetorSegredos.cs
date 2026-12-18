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
    /// Chave da API do Claude para ler extratos. Vazia: usa ANTHROPIC_API_KEY ou o login do `ant auth login`
    /// desta estação, se houver.
    /// </summary>
    public string? ChaveApiClaude { get; set; }

    /// <summary>Modelo usado na leitura de extratos.</summary>
    public string ModeloExtrato { get; set; } = "claude-opus-5-5";

    /// <summary>Modelo do assistente de NFS-e (consultas e rascunhos de nota em linguagem natural).</summary>
    public string ModeloAssistente { get; set; } = "claude-opus-5-5";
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
