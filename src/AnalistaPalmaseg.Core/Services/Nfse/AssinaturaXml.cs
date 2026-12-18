using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Schema;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Assinatura XMLDSig envelopada (RSA-SHA256, C14N) exigida pela NFS-e Nacional.</summary>
public static class AssinaturaXml
{
    /// <summary>Assina o elemento filho da raiz que tem o atributo Id (infDPS, infPedReg) e anexa a Signature à raiz.</summary>
    public static void Assinar(XmlDocument doc, X509Certificate2 certificado)
    {
        var raiz = doc.DocumentElement ?? throw new ArgumentException("XML vazio.");
        var alvo = raiz.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.HasAttribute("Id"))
            ?? throw new ArgumentException("Elemento com atributo Id não encontrado.");
        var id = alvo.GetAttribute("Id");

        var rsa = certificado.GetRSAPrivateKey() ?? throw new InvalidOperationException("Certificado sem chave RSA privada.");

        var signed = new SignedXml(doc) { SigningKey = rsa };
        signed.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigC14NTransformUrl;
        signed.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;

        var reference = new Reference($"#{id}") { DigestMethod = SignedXml.XmlDsigSHA256Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigC14NTransform());
        signed.AddReference(reference);

        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(certificado));
        signed.KeyInfo = keyInfo;

        signed.ComputeSignature();
        raiz.AppendChild(doc.ImportNode(signed.GetXml(), true));
    }

    /// <summary>Confere a assinatura (uso em testes e diagnóstico).</summary>
    public static bool Verificar(XmlDocument doc)
    {
        var sig = doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl).OfType<XmlElement>().FirstOrDefault();
        if (sig is null) return false;
        var signed = new SignedXml(doc);
        signed.LoadXml(sig);
        return signed.CheckSignature();
    }

    /// <summary>Serializa sem indentação (a indentação invalidaria a assinatura) em UTF-8 sem BOM.</summary>
    public static string ParaTexto(XmlDocument doc)
    {
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, OmitXmlDeclaration = false };
        using var ms = new MemoryStream();
        using (var xw = XmlWriter.Create(ms, settings)) doc.Save(xw);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string GzipBase64(string xml)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(Encoding.UTF8.GetBytes(xml));
        return Convert.ToBase64String(ms.ToArray());
    }

    public static string DeGzipBase64(string base64)
    {
        using var input = new MemoryStream(Convert.FromBase64String(base64));
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// Validação pelos XSD oficiais da NFS-e Nacional. Os arquivos ficam na pasta configurada em
/// <c>Nfse:PastaSchemas</c> (ex.: DPS_v1.00.xsd, pedRegEvento_v1.00.xsd e os includes).
/// Sem a pasta, a validação é pulada e a Sefin valida na transmissão.
/// </summary>
public class ValidadorSchemaNfse(NfseOptions options)
{
    private readonly Dictionary<string, XmlSchemaSet?> _cache = [];
    private readonly Lock _lock = new();

    public bool Disponivel => CarregarSchemas("DPS") is not null;

    /// <returns>Lista de erros; vazia quando válido ou quando não há schema disponível para a raiz do XML.</returns>
    public IReadOnlyList<string> Validar(XmlDocument doc)
    {
        var schemas = CarregarSchemas(doc.DocumentElement?.LocalName ?? string.Empty);
        if (schemas is null) return [];

        var erros = new List<string>();
        var copia = new XmlDocument();
        copia.LoadXml(doc.OuterXml);
        copia.Schemas = schemas;
        copia.Validate((_, e) =>
        {
            if (e.Severity == XmlSeverityType.Error) erros.Add(e.Message);
        });
        return erros;
    }

    /// <summary>Um conjunto por raiz (DPS_v*.xsd, pedRegEvento_v*.xsd); os tipos entram por xs:include.</summary>
    private XmlSchemaSet? CarregarSchemas(string raiz)
    {
        var pasta = options.PastaSchemas;
        if (raiz.Length == 0 || string.IsNullOrWhiteSpace(pasta) || !Directory.Exists(pasta)) return null;

        lock (_lock)
        {
            if (_cache.TryGetValue(raiz, out var pronto)) return pronto;
            var arquivo = Directory.GetFiles(pasta, $"{raiz}_v*.xsd").OrderDescending().FirstOrDefault();
            XmlSchemaSet? set = null;
            if (arquivo is not null)
            {
                set = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
                set.Add(DpsXmlBuilder.Namespace, arquivo);
                set.Compile();
            }
            _cache[raiz] = set;
            return set;
        }
    }
}
