using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace AnalistaPalmaseg.Core.Services.Nfse;

public record InfoCertificado(string Titular, string? Cnpj, string Thumbprint, DateTime ValidoDe, DateTime ValidoAte);

/// <summary>Leitura de certificados A1 (.pfx) no padrão ICP-Brasil.</summary>
public static partial class CertificadoDigital
{
    private const string OidCnpjIcpBrasil = "2.16.76.1.3.3";
    private const string OidSubjectAltName = "2.5.29.17";

    /// <summary>Abre o .pfx para uso em TLS/assinatura. O chamador deve descartar o certificado.</summary>
    public static X509Certificate2 Carregar(byte[] pfx, string senha, bool somenteLeitura = false)
    {
        var flags = somenteLeitura
            ? X509KeyStorageFlags.EphemeralKeySet
            : X509KeyStorageFlags.UserKeySet; // SChannel (Windows) não aceita chave efêmera em TLS cliente
        try
        {
            return X509CertificateLoader.LoadPkcs12(pfx, senha, flags);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidOperationException("Não foi possível abrir o certificado: senha incorreta ou arquivo inválido.", ex);
        }
    }

    public static InfoCertificado Ler(byte[] pfx, string senha)
    {
        using var cert = Carregar(pfx, senha, somenteLeitura: true);
        if (!cert.HasPrivateKey)
            throw new InvalidOperationException("O arquivo não contém a chave privada (é preciso o A1 completo, .pfx).");
        if (cert.GetRSAPrivateKey() is null)
            throw new InvalidOperationException("O certificado precisa ter chave RSA.");

        return new InfoCertificado(
            cert.GetNameInfo(X509NameType.SimpleName, false),
            ExtrairCnpj(cert),
            cert.Thumbprint,
            cert.NotBefore,
            cert.NotAfter);
    }

    /// <summary>CNPJ do e-CNPJ: OID 2.16.76.1.3.3 no SubjectAltName; senão, 14 dígitos no CN ("RAZÃO:CNPJ").</summary>
    public static string? ExtrairCnpj(X509Certificate2 cert)
    {
        var san = cert.Extensions.FirstOrDefault(e => e.Oid?.Value == OidSubjectAltName);
        if (san is not null)
        {
            try
            {
                var cnpj = LerOtherName(san.RawData, OidCnpjIcpBrasil);
                if (cnpj is not null && cnpj.Length >= 14) return cnpj[..14];
            }
            catch (AsnContentException) { /* cai no CN */ }
        }

        var cn = cert.GetNameInfo(X509NameType.SimpleName, false);
        var m = CnpjNoCn().Match(cn);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? LerOtherName(byte[] sanDer, string oidProcurado)
    {
        var reader = new AsnReader(sanDer, AsnEncodingRules.DER);
        var nomes = reader.ReadSequence();
        while (nomes.HasData)
        {
            var tag = nomes.PeekTag();
            if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 0)
            {
                var other = nomes.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
                var oid = other.ReadObjectIdentifier();
                var explicitValue = other.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true));
                if (oid != oidProcurado) continue;

                var vt = explicitValue.PeekTag();
                string texto = vt.TagValue switch
                {
                    (int)UniversalTagNumber.OctetString => System.Text.Encoding.ASCII.GetString(explicitValue.ReadOctetString()),
                    (int)UniversalTagNumber.PrintableString => explicitValue.ReadCharacterString(UniversalTagNumber.PrintableString),
                    (int)UniversalTagNumber.UTF8String => explicitValue.ReadCharacterString(UniversalTagNumber.UTF8String),
                    (int)UniversalTagNumber.IA5String => explicitValue.ReadCharacterString(UniversalTagNumber.IA5String),
                    _ => System.Text.Encoding.ASCII.GetString(explicitValue.ReadEncodedValue().ToArray()),
                };
                var digitos = new string(texto.Where(char.IsDigit).ToArray());
                return digitos.Length > 0 ? digitos : null;
            }
            nomes.ReadEncodedValue();
        }
        return null;
    }

    [GeneratedRegex(@"(\d{14})")]
    private static partial Regex CnpjNoCn();
}
