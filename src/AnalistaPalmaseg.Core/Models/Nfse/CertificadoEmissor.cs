namespace AnalistaPalmaseg.Core.Models;

/// <summary>
/// Certificado A1 do emissor. O .pfx e a senha ficam cifrados (AES-GCM) com a chave
/// mestra da configuração <c>Nfse:ChaveMestra</c>; nunca são gravados em claro.
/// </summary>
public class CertificadoEmissor
{
    public int Id { get; set; }
    public int EmissorId { get; set; }
    public EmissorNfse? Emissor { get; set; }

    public byte[] PfxCifrado { get; set; } = [];
    public byte[] SenhaCifrada { get; set; } = [];

    public string Titular { get; set; } = string.Empty;
    public string? CnpjCertificado { get; set; }
    public string Thumbprint { get; set; } = string.Empty;
    public DateTime ValidoDe { get; set; }
    public DateTime ValidoAte { get; set; }

    public DateTime CarregadoEm { get; set; } = DateTime.Now;
    public string? CarregadoPor { get; set; }
}
