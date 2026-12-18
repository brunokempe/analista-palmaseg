using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AnalistaPalmaseg.Core.Tests;

/// <summary>Gera um e-CNPJ autoassinado de teste (nunca um certificado real).</summary>
public static class CertificadoTeste
{
    public const string CnpjTeste = "11222333000181";
    public const string Senha = "teste123";

    public static byte[] GerarPfx(string cnpj = CnpjTeste, bool comSan = true, DateTimeOffset? validoAte = null)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN=EMPRESA TESTE LTDA:{cnpj}, O=ICP-Brasil, C=BR", rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (comSan)
            req.CertificateExtensions.Add(new X509Extension("2.5.29.17", SanComCnpj(cnpj), false));
        var ate = validoAte ?? DateTimeOffset.Now.AddYears(1);
        using var cert = req.CreateSelfSigned(ate.AddYears(-2), ate);
        return cert.Export(X509ContentType.Pfx, Senha);
    }

    private static byte[] SanComCnpj(string cnpj)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
        {
            w.WriteObjectIdentifier("2.16.76.1.3.3");
            using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                w.WriteOctetString(System.Text.Encoding.ASCII.GetBytes(cnpj));
        }
        return w.Encode();
    }
}
