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
/// Validação pelos XSD oficiais da NFS-e Nacional. Uma subpasta por versão do leiaute
/// (ex.: Schemas/Nfse/1.02/DPS_v1.02.xsd e os includes); o esquema é escolhido pelo atributo
/// <c>versao</c> do XML. A pasta padrão é a que acompanha o aplicativo; <c>Nfse:PastaSchemas</c>
/// substitui. Sem esquema para a raiz e versão, a validação é pulada e a Sefin valida na transmissão.
/// </summary>
public class ValidadorSchemaNfse(NfseOptions options)
{
    private readonly Dictionary<string, XmlSchemaSet?> _cache = [];
    private readonly Lock _lock = new();

    private string Pasta => string.IsNullOrWhiteSpace(options.PastaSchemas)
        ? Path.Combine(AppContext.BaseDirectory, "Schemas", "Nfse")
        : options.PastaSchemas;

    /// <returns>Lista de erros; vazia quando válido ou quando não há schema disponível para a raiz e versão do XML.</returns>
    public IReadOnlyList<string> Validar(XmlDocument doc)
    {
        var raiz = doc.DocumentElement;
        var schemas = raiz is null ? null : CarregarSchemas(raiz.LocalName, raiz.GetAttribute("versao"));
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

    /// <summary>Um conjunto por raiz e versão (DPS_v1.02.xsd, pedRegEvento_v1.02.xsd); os tipos entram por xs:include.</summary>
    private XmlSchemaSet? CarregarSchemas(string raiz, string versao)
    {
        var pasta = Pasta;
        if (raiz.Length == 0 || versao.Length == 0 || !Directory.Exists(pasta)) return null;

        lock (_lock)
        {
            var chave = $"{raiz}_v{versao}";
            if (_cache.TryGetValue(chave, out var pronto)) return pronto;
            var arquivo = Directory.GetFiles(pasta, $"{chave}.xsd", SearchOption.AllDirectories).FirstOrDefault();
            XmlSchemaSet? set = null;
            if (arquivo is not null)
            {
                set = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
                using var leitor = XmlReader.Create(arquivo, new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Parse, XmlResolver = new XmlUrlResolver() });
                set.Add(DpsXmlBuilder.Namespace, leitor);
                set.Compile();
            }
            _cache[chave] = set;
            return set;
        }
    }
}
