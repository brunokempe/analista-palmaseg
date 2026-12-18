using System.Globalization;
using System.Text;
using System.Xml;
using AnalistaPalmaseg.Core.Models;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>
/// Monta a DPS (Declaração de Prestação de Serviço) no leiaute da NFS-e Nacional
/// e o pedido de registro de evento (cancelamento). A assinatura é feita depois, por <see cref="AssinaturaXml"/>.
/// </summary>
public static class DpsXmlBuilder
{
    public const string Namespace = "http://www.sped.fazenda.gov.br/nfse";

    /// <summary>
    /// Versão do leiaute por ambiente. A produção restrita (homologação) está no leiaute da reforma
    /// tributária (NT 009, esquemas 1.02 de 08/12/2026), que exige finNFSe e indDest; a produção
    /// segue no 1.01 até a Receita anunciar a virada.
    /// </summary>
    public static string VersaoLeiaute(AmbienteNfse ambiente) => ambiente == AmbienteNfse.Producao ? "1.01" : "1.02";

    /// <summary>Leiaute com os campos da reforma tributária (finNFSe, indDest).</summary>
    private static bool LeiauteRtc(AmbienteNfse ambiente) => VersaoLeiaute(ambiente) != "1.01";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ── Identificadores ───────────────────────────────────────────────

    /// <summary>"DPS" + cLocEmi(7) + tpInsc(1=CPF, 2=CNPJ) + inscrição(14) + série(5) + nDPS(15) = 45 caracteres.</summary>
    public static string MontarIdDps(string codigoMunicipio, string cnpjOuCpf, string serie, long numero)
    {
        var tpInsc = cnpjOuCpf.Length == 14 ? "2" : "1";
        return $"DPS{codigoMunicipio.PadLeft(7, '0')}{tpInsc}{cnpjOuCpf.PadLeft(14, '0')}{serie.PadLeft(5, '0')}{numero.ToString(Inv).PadLeft(15, '0')}";
    }

    /// <summary>
    /// Leiaute 1.01: "PRE" + chave(50) + tipo de evento(6) + nº do pedido(3).
    /// Leiaute 1.02: "PRE" + chave(50) + tipo de evento(6), sem o nº do pedido.
    /// </summary>
    public static string MontarIdEvento(string chaveAcesso, TipoEventoNfse tipo, int numeroPedido, AmbienteNfse ambiente) =>
        LeiauteRtc(ambiente) ? $"PRE{chaveAcesso}{(int)tipo:000000}" : $"PRE{chaveAcesso}{(int)tipo:000000}{numeroPedido:000}";

    // ── DPS ───────────────────────────────────────────────────────────

    public record DadosSubstituicao(string ChaveSubstituida, string CodigoMotivo, string? Motivo);

    /// <param name="nota">Nota com Emissor, Servico e Tomador carregados e NumeroDps já reservado.</param>
    public static XmlDocument MontarDps(NotaFiscalServico nota, string versaoAplicativo, DateTimeOffset dataEmissao,
        DadosSubstituicao? substituicao = null)
    {
        var emissor = nota.Emissor ?? throw new ArgumentException("Nota sem emissor carregado.");
        var servico = nota.Servico ?? throw new ArgumentException("Nota sem serviço carregado.");
        var tomador = nota.Tomador ?? throw new ArgumentException("Nota sem tomador carregado.");
        if (nota.NumeroDps is null) throw new ArgumentException("Nota sem número de DPS.");

        ValidarRegras(nota, substituicao);

        var id = MontarIdDps(emissor.CodigoMunicipioIbge, emissor.Cnpj, nota.SerieDps, nota.NumeroDps.Value);
        var doc = new XmlDocument { PreserveWhitespace = false };
        var w = new Escritor(doc, VersaoLeiaute(nota.Ambiente));
        var rtc = LeiauteRtc(nota.Ambiente);

        var dps = w.Raiz("DPS");
        var inf = w.Filho(dps, "infDPS");
        inf.SetAttribute("Id", id);

        w.Texto(inf, "tpAmb", ((int)nota.Ambiente).ToString(Inv));
        w.Texto(inf, "dhEmi", dataEmissao.ToString("yyyy-MM-dd'T'HH:mm:sszzz", Inv));
        w.Texto(inf, "verAplic", Limitar(versaoAplicativo, 20));
        w.Texto(inf, "serie", nota.SerieDps);
        w.Texto(inf, "nDPS", nota.NumeroDps.Value.ToString(Inv));
        w.Texto(inf, "dCompet", nota.Competencia.ToString("yyyy-MM-dd", Inv));
        w.Texto(inf, "tpEmit", "1"); // 1 = prestador
        if (rtc) w.Texto(inf, "finNFSe", "0"); // 0 = NFS-e regular
        w.Texto(inf, "cLocEmi", emissor.CodigoMunicipioIbge);

        if (substituicao is not null)
        {
            var subst = w.Filho(inf, "subst");
            w.Texto(subst, "chSubstda", substituicao.ChaveSubstituida);
            w.Texto(subst, "cMotivo", substituicao.CodigoMotivo);
            if (!string.IsNullOrWhiteSpace(substituicao.Motivo))
                w.Texto(subst, "xMotivo", Limpar(substituicao.Motivo, 255));
        }

        // Prestador (o próprio emitente: não informa nome nem endereço)
        var prest = w.Filho(inf, "prest");
        w.Texto(prest, "CNPJ", emissor.Cnpj);
        w.TextoOpcional(prest, "IM", emissor.InscricaoMunicipal);
        w.TextoOpcional(prest, "fone", SomenteDigitos(emissor.Telefone));
        w.TextoOpcional(prest, "email", emissor.Email);
        var regTrib = w.Filho(prest, "regTrib");
        w.Texto(regTrib, "opSimpNac", ((int)emissor.OpcaoSimplesNacional).ToString(Inv));
        if (emissor.OpcaoSimplesNacional == OpcaoSimplesNacional.MeEpp)
            w.Texto(regTrib, "regApTribSN", "1"); // 1 = tributos federais e municipal pelo SN
        w.Texto(regTrib, "regEspTrib", emissor.RegimeEspecialTributacao.ToString(Inv));

        // Tomador
        var toma = w.Filho(inf, "toma");
        w.Texto(toma, tomador.TipoPessoa == TipoPessoa.Juridica ? "CNPJ" : "CPF", tomador.Documento);
        w.Texto(toma, "xNome", Limpar(tomador.Nome, 300));
        if (EnderecoCompleto(tomador))
        {
            var end = w.Filho(toma, "end");
            var endNac = w.Filho(end, "endNac");
            w.Texto(endNac, "cMun", tomador.CodigoMunicipioIbge!);
            w.Texto(endNac, "CEP", tomador.Cep!);
            w.Texto(end, "xLgr", Limpar(tomador.Logradouro!, 255));
            w.Texto(end, "nro", Limpar(tomador.Numero!, 60));
            w.TextoOpcional(end, "xCpl", tomador.Complemento is null ? null : Limpar(tomador.Complemento, 156));
            w.Texto(end, "xBairro", Limpar(tomador.Bairro!, 60));
        }
        w.TextoOpcional(toma, "fone", SomenteDigitos(tomador.Telefone));
        w.TextoOpcional(toma, "email", tomador.Email);
        if (rtc) w.Texto(inf, "indDest", "0"); // 0 = destinatário é o próprio tomador

        // Serviço
        var serv = w.Filho(inf, "serv");
        var locPrest = w.Filho(serv, "locPrest");
        w.Texto(locPrest, "cLocPrestacao", emissor.CodigoMunicipioIbge);
        var cServ = w.Filho(serv, "cServ");
        w.Texto(cServ, "cTribNac", servico.CodigoTributacaoNacional);
        w.TextoOpcional(cServ, "cTribMun", servico.CodigoTributacaoMunicipal);
        if (rtc) w.TextoOpcional(cServ, "cNBS", servico.CodigoNbs); // no 1.02 vem antes de xDescServ
        w.Texto(cServ, "xDescServ", Limpar(nota.Descricao, 2000));
        if (!rtc) w.TextoOpcional(cServ, "cNBS", servico.CodigoNbs);

        // Valores
        var valores = w.Filho(inf, "valores");
        var vServPrest = w.Filho(valores, "vServPrest");
        w.Texto(vServPrest, "vServ", Dec(nota.ValorServico));
        if (nota.DescontoIncondicionado > 0)
        {
            var desc = w.Filho(valores, "vDescCondIncond");
            w.Texto(desc, "vDescIncond", Dec(nota.DescontoIncondicionado));
        }
        var trib = w.Filho(valores, "trib");
        var tribMun = w.Filho(trib, "tribMun");
        w.Texto(tribMun, "tribISSQN", "1"); // 1 = operação tributável
        w.Texto(tribMun, "tpRetISSQN", nota.IssRetido ? "2" : "1"); // 1 = não retido; 2 = retido pelo tomador
        // Premissa a confirmar na homologação: pAliq só vai quando o ISS do optante ME/EPP é retido;
        // nos demais casos a Sefin aplica a alíquota parametrizada pelo município.
        if (nota.IssRetido && emissor.OpcaoSimplesNacional == OpcaoSimplesNacional.MeEpp && nota.AliquotaIss > 0)
            w.Texto(tribMun, "pAliq", Dec(nota.AliquotaIss));
        var totTrib = w.Filho(trib, "totTrib");
        if (emissor.OpcaoSimplesNacional == OpcaoSimplesNacional.MeEpp)
            w.Texto(totTrib, "pTotTribSN", Dec(nota.AliquotaTributos));
        else
            w.Texto(totTrib, "indTotTrib", "0"); // 0 = não informar valor aproximado

        return doc;
    }

    // ── Pedido de evento (cancelamento) ───────────────────────────────

    public static XmlDocument MontarPedidoCancelamento(string chaveAcesso, AmbienteNfse ambiente, string cnpjAutor,
        int numeroPedido, string codigoMotivo, string motivo, string versaoAplicativo, DateTimeOffset dataEvento)
    {
        if (chaveAcesso.Length != 50) throw new InvalidOperationException("Chave de acesso deve ter 50 caracteres.");
        if (codigoMotivo is not ("1" or "2" or "9"))
            throw new InvalidOperationException("Motivo do cancelamento: 1 (erro na emissão), 2 (serviço não prestado) ou 9 (outros).");
        var xMotivo = Limpar(motivo, 255);
        if (xMotivo.Length < 15) throw new InvalidOperationException("Descreva o motivo do cancelamento com pelo menos 15 caracteres.");

        var doc = new XmlDocument();
        var w = new Escritor(doc, VersaoLeiaute(ambiente));
        var ped = w.Raiz("pedRegEvento");
        var inf = w.Filho(ped, "infPedReg");
        inf.SetAttribute("Id", MontarIdEvento(chaveAcesso, TipoEventoNfse.Cancelamento, numeroPedido, ambiente));
        w.Texto(inf, "tpAmb", ((int)ambiente).ToString(Inv));
        w.Texto(inf, "verAplic", Limitar(versaoAplicativo, 20));
        w.Texto(inf, "dhEvento", dataEvento.ToString("yyyy-MM-dd'T'HH:mm:sszzz", Inv));
        w.Texto(inf, "CNPJAutor", cnpjAutor);
        w.Texto(inf, "chNFSe", chaveAcesso);
        if (!LeiauteRtc(ambiente)) w.Texto(inf, "nPedRegEvento", numeroPedido.ToString(Inv)); // removido no 1.02
        var e = w.Filho(inf, "e101101");
        w.Texto(e, "xDesc", "Cancelamento de NFS-e");
        w.Texto(e, "cMotivo", codigoMotivo);
        w.Texto(e, "xMotivo", xMotivo);
        return doc;
    }

    // ── Regras de validação antes de montar ───────────────────────────

    public static void ValidarRegras(NotaFiscalServico nota, DadosSubstituicao? substituicao)
    {
        var erros = new List<string>();
        if (nota.ValorServico <= 0) erros.Add("Valor do serviço deve ser maior que zero.");
        if (nota.DescontoIncondicionado < 0 || nota.DescontoIncondicionado >= nota.ValorServico)
            erros.Add("Desconto incondicionado deve ser menor que o valor do serviço.");
        if (string.IsNullOrWhiteSpace(nota.Descricao)) erros.Add("Informe a descrição do serviço.");
        if (nota.Descricao.Length > 2000) erros.Add("Descrição do serviço com mais de 2000 caracteres.");
        if (nota.Competencia.Date > DateTime.Today) erros.Add("A competência não pode ser futura.");
        if (nota.SerieDps.Length is 0 or > 5 || !nota.SerieDps.All(char.IsDigit)) erros.Add("Série da DPS inválida.");
        if (nota.IssRetido && nota.Tomador is { } t && FaltasEnderecoRetencao(t) is { } faltas) erros.Add(faltas);

        if (substituicao is not null)
        {
            if (substituicao.ChaveSubstituida.Length != 50) erros.Add("Chave da nota substituída inválida.");
            if (substituicao.CodigoMotivo is not ("01" or "02" or "03" or "04" or "05" or "99"))
                erros.Add("Código de motivo da substituição inválido.");
            // E0078: cMotivo = 99 exige xMotivo.
            if (substituicao.CodigoMotivo == "99" && (substituicao.Motivo?.Trim().Length ?? 0) < 15)
                erros.Add("Motivo 99 (outros) exige descrição do motivo com pelo menos 15 caracteres.");
        }

        if (erros.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, erros));
    }

    /// <summary>
    /// E0237: com ISS retido pelo tomador, a Sefin exige o endereço nacional completo dele na DPS.
    /// Devolve a mensagem com o que falta, ou null se o endereço está completo.
    /// </summary>
    public static string? FaltasEnderecoRetencao(Tomador t)
    {
        if (EnderecoCompleto(t)) return null;
        var faltam = new List<string>();
        if (t.Cep is not { Length: 8 }) faltam.Add("CEP");
        if (t.CodigoMunicipioIbge is not { Length: 7 }) faltam.Add("código IBGE do município");
        if (string.IsNullOrWhiteSpace(t.Logradouro)) faltam.Add("logradouro");
        if (string.IsNullOrWhiteSpace(t.Numero)) faltam.Add("número");
        if (string.IsNullOrWhiteSpace(t.Bairro)) faltam.Add("bairro");
        return $"Com ISS retido pelo tomador, a Sefin exige o endereço completo de {t.Nome} (rejeição E0237). " +
               $"Falta: {string.Join(", ", faltam)}. Complete em Configuração da NFS-e › Tomadores.";
    }

    public static bool EnderecoCompleto(Tomador t) =>
        t.CodigoMunicipioIbge is { Length: 7 } && t.Cep is { Length: 8 } &&
        !string.IsNullOrWhiteSpace(t.Logradouro) && !string.IsNullOrWhiteSpace(t.Numero) &&
        !string.IsNullOrWhiteSpace(t.Bairro);

    private static string Dec(decimal v) => NfseRegras.Arredondar(v).ToString("0.00", Inv);

    private static string? SomenteDigitos(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : new string(s.Where(char.IsDigit).ToArray()) is { Length: > 0 } d ? d : null;

    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Remove caracteres de controle (exceto quebra de linha) e espaços nas pontas.</summary>
    public static string Limpar(string s, int max)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Trim())
            if (!char.IsControl(c) || c == '\n') sb.Append(c);
        return Limitar(sb.ToString().Replace("\n", " ").Trim(), max);
    }

    private sealed class Escritor(XmlDocument doc, string versao)
    {
        public XmlElement Raiz(string nome)
        {
            doc.AppendChild(doc.CreateXmlDeclaration("1.0", "UTF-8", null));
            var e = doc.CreateElement(nome, Namespace);
            e.SetAttribute("versao", versao);
            doc.AppendChild(e);
            return e;
        }

        public XmlElement Filho(XmlElement pai, string nome)
        {
            var e = doc.CreateElement(nome, Namespace);
            pai.AppendChild(e);
            return e;
        }

        public void Texto(XmlElement pai, string nome, string valor) => Filho(pai, nome).InnerText = valor;

        public void TextoOpcional(XmlElement pai, string nome, string? valor)
        {
            if (!string.IsNullOrWhiteSpace(valor)) Texto(pai, nome, valor.Trim());
        }
    }
}
