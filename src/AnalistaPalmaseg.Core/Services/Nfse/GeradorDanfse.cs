using System.Globalization;
using System.Xml;
using AnalistaPalmaseg.Core.Models;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>
/// Gera o DANFSe (Documento Auxiliar da NFS-e) a partir do XML autorizado, conforme a NT 008
/// SE/CGNFS-e v1.03 (DANFSe v2.1). A API de DANFSe do ADN foi suspensa em 03/08/2026: o PDF passa a
/// ser gerado pelo sistema emissor. Só imprime o que está no XML; campos vazios saem com "-".
/// </summary>
public static class GeradorDanfse
{
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    private const string FonteTitulo = "Arial";
    private static readonly string[] FonteConteudo = ["Microsoft Sans Serif", "Arial", "Liberation Sans", "DejaVu Sans"];
    private static readonly Color Cinza = Color.FromHex("#F2F2F2"); // cinza claro 5%

    static GeradorDanfse()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable = false;
        QuestPDF.Settings.UseEnvironmentFonts = true; // Arial / Microsoft Sans Serif do Windows (NT 008, item 2.4)
        var fontesWindows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (Directory.Exists(fontesWindows) && !QuestPDF.Settings.FontDiscoveryPaths.Contains(fontesWindows))
            QuestPDF.Settings.FontDiscoveryPaths.Add(fontesWindows);
    }

    /// <param name="xmlNfse">XML da NFS-e autorizada (com a DPS embutida).</param>
    /// <param name="status">Situação no gestor: Cancelada/Substituida põem a marca d'água.</param>
    /// <param name="nomeMunicipio">Nome do município pelo código IBGE (o XML só traz o código do tomador).</param>
    public static byte[] Gerar(string xmlNfse, StatusNota status = StatusNota.Autorizada, Func<string, string?>? nomeMunicipio = null)
    {
        var x = new LeitorNfse(xmlNfse, nomeMunicipio);
        var qr = new PngByteQRCode(new QRCodeGenerator().CreateQrCode(
            SefinClient.UrlConsultaPublica(x.Chave, x.Dps("tpAmb") == "1" ? AmbienteNfse.Producao : AmbienteNfse.Homologacao), QRCodeGenerator.ECCLevel.M)).GetGraphic(10);

        var marca = status switch
        {
            StatusNota.Cancelada => "CANCELADA",
            StatusNota.Substituida => "SUBSTITUÍDA",
            _ => null,
        };

        return Document.Create(doc => doc.Page(p =>
        {
            p.Size(PageSizes.A4);
            p.Margin(0.3f, Unit.Centimetre);
            p.DefaultTextStyle(t => t.FontFamily(FonteConteudo).FontSize(7).FontColor(Colors.Black));
            if (marca is not null)
                p.Foreground().AlignCenter().AlignMiddle().Rotate(-45)
                    .Text(marca).FontFamily(FonteTitulo).FontSize(80).FontColor(Color.FromHex("#A6A6A6"));

            p.Content().Border(1).Column(col =>
            {
                Cabecalho(col.Item(), x);
                DadosNfse(col.Item(), x, qr);
                Prestador(col.Item(), x);
                Pessoa(col.Item(), x, "toma", "TOMADOR / ADQUIRENTE", "TOMADOR/ADQUIRENTE DA OPERAÇÃO NÃO IDENTIFICADO NA NFS-e", comIm: true);
                if (x.Dps("indDest") == "0" || (x.Dps("indDest") is null && x.Dps("dest") is null))
                    Aviso(col.Item(), "O DESTINATÁRIO É O PRÓPRIO TOMADOR/ADQUIRENTE DA OPERAÇÃO");
                else
                    Pessoa(col.Item(), x, "dest", "DESTINATÁRIO DA OPERAÇÃO", "DESTINATÁRIO DA OPERAÇÃO NÃO IDENTIFICADO NA NFS-e", comIm: false);
                Pessoa(col.Item(), x, "interm", "INTERMEDIÁRIO DA OPERAÇÃO", "INTERMEDIÁRIO DA OPERAÇÃO NÃO IDENTIFICADO NA NFS-e", comIm: true);
                Servico(col.Item(), x);
                TributacaoMunicipal(col.Item(), x);
                TributacaoFederal(col.Item(), x);
                IbsCbs(col.Item(), x);
                if (x.Dps("prest/regTrib/opSimpNac") is not (null or "1")) SimplesNacional(col.Item(), x);
                ValorTotal(col.Item(), x);
                InformacoesComplementares(col.Item().Extend(), x); // ocupa o que sobra da página (NT 008, 2.3)
            });
        })).GeneratePdf();
    }

    // ── Blocos ────────────────────────────────────────────────────────

    private static void Cabecalho(IContainer c, LeitorNfse x)
    {
        c.Background(Cinza).BorderBottom(0.5f).MinHeight(1.16f, Unit.Centimetre).PaddingVertical(2).Row(r =>
        {
            r.ConstantItem(5.09f, Unit.Centimetre).AlignMiddle().PaddingLeft(0.19f, Unit.Centimetre).Row(l =>
            {
                l.AutoItem().AlignMiddle().Text("NFS-e").FontFamily(FonteTitulo).Bold().FontSize(16).FontColor(Color.FromHex("#1F4E79"));
                l.AutoItem().AlignMiddle().PaddingLeft(4).Text("Nota Fiscal de\nServiço eletrônica").FontFamily(FonteTitulo).FontSize(6);
            });
            r.RelativeItem().AlignCenter().AlignMiddle().Column(col =>
            {
                col.Item().AlignCenter().Text("DANFSe v2.1").FontFamily(FonteTitulo).Bold().FontSize(9);
                col.Item().AlignCenter().Text("Documento Auxiliar da NFS-e").FontFamily(FonteTitulo).Bold().FontSize(9);
                if (x.Dps("tpAmb") == "2")
                    col.Item().AlignCenter().Text("NFS-e SEM VALIDADE JURÍDICA").FontFamily(FonteTitulo).Bold().FontSize(9)
                        .FontColor(Color.FromHex("#FF0000"));
            });
            r.ConstantItem(5.09f, Unit.Centimetre).AlignMiddle().PaddingRight(0.1f, Unit.Centimetre).Column(col =>
            {
                var item = x.Nfse("cTribNac") ?? x.Dps("serv/cServ/cTribNac");
                if (item is null || !item.StartsWith("99"))
                    col.Item().Text($"Município: {x.Nfse("xLocEmi") ?? "-"} / {x.Nfse("emit/enderNac/UF") ?? Uf(x.Dps("cLocEmi"))}").FontSize(8);
                col.Item().Text("Ambiente Gerador: " + (x.Nfse("ambGer") switch
                    { "1" => "Prefeitura", "2" => "Sistema Nacional da NFS-e", var v => v ?? "-" })).FontSize(6);
                col.Item().Text("Tipo de Ambiente: " + (x.Dps("tpAmb") switch
                    { "1" => "Produção", "2" => "Produção Restrita (Homologação)", var v => v ?? "-" })).FontSize(6);
            });
        });
    }

    private static void DadosNfse(IContainer c, LeitorNfse x, byte[] qr)
    {
        c.BorderBottom(0.5f).Row(r =>
        {
            r.RelativeItem().Column(col =>
            {
                col.Item().Element(e => CampoId(e, "CHAVE DE ACESSO DA NFS-E", x.Chave));
                col.Item().Row(l =>
                {
                    l.RelativeItem().Element(e => CampoId(e, "NÚMERO DA NFS-E", x.Nfse("nNFSe")));
                    l.RelativeItem().Element(e => CampoId(e, "COMPETÊNCIA DA NFS-E", Data(x.Dps("dCompet"))));
                    l.RelativeItem().Element(e => CampoId(e, "DATA E HORA DA EMISSÃO DA NFS-E", DataHora(x.Nfse("dhProc"))));
                });
                col.Item().Row(l =>
                {
                    l.RelativeItem().Element(e => CampoId(e, "NÚMERO DA DPS", x.Dps("nDPS")));
                    l.RelativeItem().Element(e => CampoId(e, "SÉRIE DA DPS", x.Dps("serie")));
                    l.RelativeItem().Element(e => CampoId(e, "DATA E HORA DA EMISSÃO DA DPS", DataHora(x.Dps("dhEmi"))));
                });
                col.Item().Row(l =>
                {
                    l.RelativeItem().Background(Cinza).Element(e => CampoId(e, "EMITENTE DA NFS-E", x.Dps("tpEmit") switch
                        { "1" => "Prestador", "2" => "Tomador", "3" => "Intermediário", var v => v }));
                    l.RelativeItem().Element(e => CampoId(e, "SITUAÇÃO DA NFS-E", Limitar(x.Nfse("cStat") switch
                    {
                        "100" => "NFS-e Gerada", "101" => "NFS-e de Substituição Gerada", "102" => "NFS-e de Decisão Judicial",
                        "103" => "NFS-e Avulsa", "107" => "NFS-e MEI", var v => v,
                    }, 37)));
                    l.RelativeItem().Element(e => CampoId(e, "FINALIDADE", x.Dps("finNFSe") switch
                        { "0" => "NFS-e regular", null => "NFS-e regular", var v => v }));
                });
            });
            r.ConstantItem(5.09f, Unit.Centimetre).Padding(0.1f, Unit.Centimetre).Column(col =>
            {
                col.Item().AlignCenter().Width(1.6f, Unit.Centimetre).Height(1.6f, Unit.Centimetre).Image(qr).FitArea();
                col.Item().PaddingTop(2).AlignCenter().Text(
                        "A autenticidade desta NFS-e pode ser verificada\npela leitura deste código QR ou pela consulta da\nchave de acesso no portal nacional da NFS-e")
                    .FontSize(6).AlignCenter();
            });
        });
    }

    private static void Prestador(IContainer c, LeitorNfse x)
    {
        const string p = "prest/";
        var end = Endereco(x, "prest") ?? Endereco(x, "emit", noNfse: true);
        Grade(c, t =>
        {
            Titulo(t, "PRESTADOR / FORNECEDOR");
            Campo(t, "CNPJ / CPF / NIF", Documento(x.Dps(p + "CNPJ") ?? x.Dps(p + "CPF") ?? x.Dps(p + "NIF")));
            Campo(t, "Indicador Municipal (Inscrição)", x.Dps(p + "IM") ?? x.Nfse("emit/IM"));
            Campo(t, "Telefone", x.Dps(p + "fone") ?? x.Nfse("emit/fone"));
            Campo(t, "Nome / Nome Empresarial", Limitar(x.Dps(p + "xNome") ?? x.Nfse("emit/xNome"), 77), 2);
            Campo(t, "Município / Sigla UF", end?.Municipio);
            Campo(t, "Código IBGE / CEP", end?.IbgeCep);
            Campo(t, "Endereço", Limitar(end?.Linha, 77), 2);
            Campo(t, "E-mail", x.Dps(p + "email") ?? x.Nfse("emit/email"), 2);
            Campo(t, "Simples Nacional na Data de Competência", x.Dps(p + "regTrib/opSimpNac") switch
            {
                "1" => "Não Optante", "2" => "Optante - MEI", "3" => "Optante - ME/EPP", var v => v,
            });
            Campo(t, "Regime de Apuração Tributária pelo SN", Limitar(x.Dps(p + "regTrib/regApTribSN") switch
            {
                "1" => "Regime de apuração dos tributos federais e municipal pelo Simples Nacional",
                "2" => "Tributos federais pelo SN e ISSQN por fora do SN conforme legislação municipal",
                "3" => "Tributos federais e municipal por fora do SN conforme respectivas legislações",
                var v => v,
            }, 77), 2);
            Campo(t, "Reg. Apur. Tributária pelo SN para IBS/CBS", x.Dps(p + "regTrib/regApIBSCBSSN") switch
            {
                "1" => "IBS e CBS apurados pelo SN", "2" => "IBS e CBS por fora do SN", var v => v,
            });
        });
    }

    private static void Pessoa(IContainer c, LeitorNfse x, string grupo, string titulo, string ausente, bool comIm)
    {
        if (x.Dps(grupo) is null) { Aviso(c, ausente); return; }
        var p = grupo + "/";
        var end = Endereco(x, grupo);
        Grade(c, t =>
        {
            Titulo(t, titulo);
            Campo(t, "CNPJ / CPF / NIF", Documento(x.Dps(p + "CNPJ") ?? x.Dps(p + "CPF") ?? x.Dps(p + "NIF")));
            if (comIm) Campo(t, "Indicador Municipal (Inscrição)", x.Dps(p + "IM"));
            else Campo(t, "", null);
            Campo(t, "Telefone", x.Dps(p + "fone"));
            Campo(t, "Nome / Nome Empresarial", Limitar(x.Dps(p + "xNome"), 77), 2);
            Campo(t, "Município / Sigla UF", end?.Municipio);
            Campo(t, "Código IBGE / CEP", end?.IbgeCep);
            Campo(t, "Endereço", Limitar(end?.Linha, 77), 2);
            Campo(t, "E-mail", x.Dps(p + "email"), 2);
        });
    }

    private static void Servico(IContainer c, LeitorNfse x)
    {
        const string s = "serv/cServ/";
        var cTribNac = x.Dps(s + "cTribNac");
        var cTribMun = x.Dps(s + "cTribMun");
        var cod = cTribNac is { Length: 6 } ? $"{cTribNac[..2]}.{cTribNac[2..4]}.{cTribNac[4..]}" : cTribNac;
        if (cTribMun is not null) cod += " / " + cTribMun;
        var nbs = x.Dps(s + "cNBS");
        if (nbs is { Length: 9 }) nbs = $"{nbs[..1]}.{nbs[1..5]}.{nbs[5..7]}.{nbs[7..]}";
        var pais = x.Dps("serv/locPrest/cPaisPrestacao") ?? "BR";
        var local = x.Nfse("xLocPrestacao") is { } loc
            ? $"{loc} / {Uf(x.Dps("serv/locPrest/cLocPrestacao"))} / {pais}"
            : x.Dps("serv/locPrest/cLocPrestacao") is { } cl ? $"{cl} / {Uf(cl)} / {pais}" : null;

        Grade(c, t =>
        {
            Titulo(t, "SERVIÇO PRESTADO");
            Campo(t, "Código de Tributação Nacional / Municipal", cod);
            Campo(t, "Código da NBS", nbs);
            Campo(t, "Local da Prestação / Sigla UF / País", local);
            t.Cell().ColumnSpan(4).PaddingHorizontal(2).PaddingVertical(1)
                .Text(Limitar(x.Nfse("xTribMun") ?? x.Nfse("xTribNac"), 167) ?? "-");
            if (x.Dps(s + "cAtvSN") is { } atv)
                Campo(t, "Código da Atividade do Simples Nacional", atv, 4);
            Campo(t, "Descrição do Serviço", Limitar(x.Dps(s + "xDescServ"), 1297), 4);
        });
    }

    private static void TributacaoMunicipal(IContainer c, LeitorNfse x)
    {
        const string m = "valores/trib/tribMun/";
        if (x.Dps(m + "tribISSQN") is null) { Aviso(c, "TRIBUTAÇÃO MUNICIPAL (ISSQN) - OPERAÇÃO NÃO SUJEITA AO ISSQN"); return; }

        var regEsp = x.Dps("prest/regTrib/regEspTrib") switch
        {
            "0" => null, "1" => "Ato Cooperado (Cooperativa)", "2" => "Estimativa", "3" => "Microempresa Municipal",
            "4" => "Notário ou Registrador", "5" => "Profissional Autônomo", "6" => "Sociedade de Profissionais",
            "9" => "Outros", var v => v,
        };
        var imunidade = x.Dps(m + "tpImunidade") switch
        {
            null => null, "0" => "Imunidade (tipo não informado)", "1" => "Patrimônio, renda ou serviços, uns dos outros",
            "2" => "Templos de qualquer culto", "3" => "Partidos, sindicatos, educação e assistência social",
            "4" => "Livros, jornais, periódicos e o papel...", "5" => "Fonogramas e videofonogramas musicais...", var v => v,
        };
        var suspensao = x.Dps(m + "exigSusp/tpSusp") switch
        {
            null => null, "1" => "Exigibilidade Suspensa por Decisão Judicial", "2" => "Exigibilidade Suspensa por Processo Adm.",
            var v => v,
        };
        var beneficio = x.Nfse("valores/tpBM") switch
        {
            null => null, "1" => "Isenção", "2" => "Redução da BC em %", "3" => "Redução da BC em valor", "4" => "Alíquota diferenciada",
            var v => v,
        };
        var calcBm = x.Nfse("valores/vCalcBM") ?? x.Dps(m + "BM/vRedBCBM");
        var ajustes = x.Dps("valores/vAjusteBC/vAjusteBCISSQN") ?? x.Nfse("valores/vCalcAjusteBCISSQN");
        var descIncond = x.Dps("valores/vDescCondIncond/vDescIncond");
        var incid = x.Nfse("xLocIncid") is { } li
            ? $"{li} / {Uf(x.Nfse("cLocIncid"))} / {x.Dps(m + "cPaisResult") ?? "BR"}"
            : null;

        Grade(c, t =>
        {
            Titulo(t, "TRIBUTAÇÃO MUNICIPAL (ISSQN)");
            Campo(t, "Tipo de Tributação do ISSQN", x.Dps(m + "tribISSQN") switch
            {
                "1" => "Operação Tributável", "2" => "Imunidade", "3" => "Exportação de Serviço", "4" => "Não Incidência", var v => v,
            });
            Campo(t, "Município / Sigla UF / País da Incidência do ISSQN", incid, 2);
            if (regEsp is not null || imunidade is not null || suspensao is not null || x.Dps(m + "exigSusp/nProcesso") is not null)
            {
                Campo(t, "Regime Especial de Tributação do ISSQN", regEsp);
                Campo(t, "Tipo de Imunidade do ISSQN", Limitar(imunidade, 37));
                Campo(t, "Suspensão da Exigibilidade do ISSQN", Limitar(suspensao, 37));
                Campo(t, "Número Processo Suspensão", x.Dps(m + "exigSus/nProcesso") ?? x.Dps(m + "exigSusp/nProcesso"));
            }
            if (beneficio is not null || calcBm is not null || ajustes is not null || descIncond is not null)
            {
                Campo(t, "Benefício Municipal", beneficio);
                Campo(t, "Cálculo do BM", Moeda(calcBm));
                Campo(t, "Total de Ajustes (Deduções/Reduções)", Moeda(ajustes));
                Campo(t, "Desconto Incondicionado", Moeda(descIncond));
            }
            Campo(t, "BC ISSQN", Moeda(x.Nfse("valores/vBC")));
            Campo(t, "Alíquota Aplicada", Percentual(x.Nfse("valores/pAliqAplic")));
            Campo(t, "Retenção do ISSQN", x.Dps(m + "tpRetISSQN") switch
            {
                "1" => "Não Retido", "2" => "Retido pelo Tomador", "3" => "Retido pelo Intermediário", var v => v,
            });
            Campo(t, "ISSQN Apurado", Moeda(x.Nfse("valores/vISSQN")));
        });
    }

    private static void TributacaoFederal(IContainer c, LeitorNfse x)
    {
        const string f = "valores/trib/tribFed/";
        var tpRet = x.Dps(f + "piscofins/tpRetPisCofins");
        var pis = x.Dps(f + "piscofins/vPis");
        var cofins = x.Dps(f + "piscofins/vCofins");
        var csll = x.Dps(f + "vRetCSLL");
        var sociais = tpRet == "1" ? Soma(csll, pis, cofins) : csll;
        var competencia = DateTime.TryParse(x.Dps("dCompet"), Br, out var dc) ? dc : DateTime.Today;

        Grade(c, t =>
        {
            Titulo(t, "TRIBUTAÇÃO FEDERAL (EXCETO CBS)");
            Campo(t, "IRRF", Moeda(x.Dps(f + "vRetIRRF")));
            Campo(t, "Contribuição Previdenciária - Retida", Moeda(x.Dps(f + "vRetCP")));
            Campo(t, "Contribuições Sociais - Retidas", Moeda(sociais));
            if (competencia.Year <= 2026)
            {
                Campo(t, "PIS - Débito Apuração Própria", tpRet == "1" ? "R$ 0,00" : Moeda(pis));
                Campo(t, "COFINS - Débito Apuração Própria", tpRet == "1" ? "R$ 0,00" : Moeda(cofins));
                Campo(t, "Descrição Contrib. Sociais - Retidas", tpRet switch
                {
                    null => null, "0" => "PIS/COFINS/CSLL Não Retidos", "1" => "PIS/COFINS Retidos", "2" => "PIS/COFINS Não Retidos",
                    "3" => "PIS/COFINS/CSLL Retidos", "4" => "PIS/COFINS Retidos, CSLL Não Retido",
                    "5" => "PIS Retido, COFINS/CSLL Não Retido", "6" => "COFINS Retido, PIS/CSLL Não Retido",
                    "7" => "PIS Não Retido, COFINS/CSLL Retidos", "8" => "PIS/COFINS Não Retidos, CSLL Retido",
                    "9" => "COFINS Não Retido, PIS/CSLL Retidos", var v => v,
                }, 2);
            }
        });
    }

    private static void IbsCbs(IContainer c, LeitorNfse x)
    {
        const string v = "IBSCBS/valores/";
        const string tot = "IBSCBS/totCIBS/";
        var cst = x.Dps("IBSCBS/valores/trib/gIBSCBS/CST") ?? x.Dps("IBSCBS/valores/trib/CST");
        var cls = x.Dps("IBSCBS/valores/trib/gIBSCBS/cClassTrib") ?? x.Dps("IBSCBS/valores/trib/cClassTrib");
        var indOp = Juntar(" / ", x.Dps("IBSCBS/cIndOp"), x.Nfse("IBSCBS/cLocalidadeIncid"), x.Nfse("IBSCBS/xLocalidadeIncid"),
            x.Nfse("IBSCBS/cLocalidadeIncid") is { } cli ? Uf(cli) : null);
        var ajustes = x.Dps("IBSCBS") is null ? null : Soma(x.Dps("valores/vDescCondIncond/vDescIncond"),
            x.Nfse("IBSCBS/valores/vCalcAjusteBCIBSCBS"), x.Nfse("valores/vISSQN"),
            x.Dps("valores/trib/tribFed/piscofins/vPis"), x.Dps("valores/trib/tribFed/piscofins/vCofins"),
            x.Dps("valores/vAjusteBC/vAjusteBCIBSCBSComExt"), absoluto: true);

        Grade(c, t =>
        {
            Titulo(t, "TRIBUTAÇÃO IBS / CBS");
            Campo(t, "CST / cClassTrib", Juntar(" / ", cst, cls));
            Campo(t, "Indicador de Operação / Código IBGE Incidência / Município Incidência / Sigla UF", indOp, 2);
            Campo(t, "Ajustes da Base de Cálculo", Moeda(ajustes));
            Campo(t, "Base de Cálculo Após Ajustes", Moeda(x.Nfse(v + "vBC")));
            Campo(t, "Red. Alíquota IBS / Red. Alíquota CBS", Juntar(" / ", Percentual(x.Nfse(v + "uf/pRedAliqUF")),
                Percentual(x.Nfse(v + "mun/pRedAliqMun")), Percentual(x.Nfse(v + "fed/pRedAliqCBS"))));
            Campo(t, "Alíquota - IBS UF / IBS Mun", Juntar(" / ", Percentual(x.Nfse(v + "uf/pIBSUF")), Percentual(x.Nfse(v + "mun/pIBSMun"))));
            Campo(t, "Alíq. Efetiva Municipal - IBS", Percentual(x.Nfse(v + "mun/pAliqEfetMun")));
            Campo(t, "Valor Apurado Municipal - IBS", Moeda(x.Nfse(tot + "gIBS/gIBSMunTot/vIBSMun")));
            Campo(t, "Alíq. Efetiva Estadual - IBS", Percentual(x.Nfse(v + "uf/pAliqEfetUF")));
            Campo(t, "Valor Apurado Estadual - IBS", Moeda(x.Nfse(tot + "gIBS/gIBSUFTot/vIBSUF")));
            Campo(t, "Valor Total Apurado - IBS", Moeda(x.Nfse(tot + "gIBS/vIBSTot")));
            Campo(t, "Alíquota - CBS", Percentual(x.Nfse(v + "fed/pCBS")));
            Campo(t, "Alíquota Efetiva - CBS", Percentual(x.Nfse(v + "fed/pAliqEfetCBS")));
            Campo(t, "Valor Total Apurado - CBS", Moeda(x.Nfse(tot + "gCBS/vCBS")));
        });
    }

    private static void SimplesNacional(IContainer c, LeitorNfse x)
    {
        const string sn = "IBSCBS/totCIBS/gTribSN/";
        Grade(c, t =>
        {
            Titulo(t, "SIMPLES NACIONAL");
            Campo(t, "Receita Bruta no Simples Nacional", Moeda(x.Nfse("IBSCBS/valores/vReceitaBrutaSN")), 3);
            if (x.Nfse(sn + "pIBSSN") is not null || x.Nfse(sn + "vIBSSN") is not null
                || x.Nfse(sn + "pCBSSN") is not null || x.Nfse(sn + "vCBSSN") is not null)
            {
                Campo(t, "Alíq. Total do IBS no Simples Nacional", Percentual(x.Nfse(sn + "pIBSSN")));
                Campo(t, "Valor Apurado do IBS no Simples Nacional", Moeda(x.Nfse(sn + "vIBSSN")));
                Campo(t, "Alíq. da CBS no Simples Nacional", Percentual(x.Nfse(sn + "pCBSSN")));
                Campo(t, "Valor Apurado da CBS no Simples Nacional", Moeda(x.Nfse(sn + "vCBSSN")));
            }
        });
    }

    private static void ValorTotal(IContainer c, LeitorNfse x)
    {
        var ibs = x.Nfse("IBSCBS/totCIBS/gIBS/vIBSTot");
        var cbs = x.Nfse("IBSCBS/totCIBS/gCBS/vCBS");
        var total = x.Dps("IBSCBS") is null ? x.Nfse("valores/vLiq") : x.Nfse("IBSCBS/totCIBS/vTotNF");
        Grade(c, t =>
        {
            Titulo(t, "VALOR TOTAL DA NFS-E");
            Campo(t, "Valor da Operação / Serviço", Moeda(x.Dps("valores/vServPrest/vServ")));
            Campo(t, "Desconto Incondicionado", Moeda(x.Dps("valores/vDescCondIncond/vDescIncond")));
            Campo(t, "Desconto Condicionado", Moeda(x.Dps("valores/vDescCondIncond/vDescCond")));
            Campo(t, "Total das Retenções (ISSQN / Federais)", Moeda(x.Nfse("valores/vTotalRet")));
            Campo(t, "Valor Líquido da NFS-e", Moeda(x.Nfse("valores/vLiq")));
            Campo(t, "Total do IBS/CBS", Moeda(ibs is null && cbs is null ? null : Soma(ibs, cbs)));
            Campo(t, "Valor Líquido da NFS-e + IBS/CBS", Moeda(total), fundo: true);
        });
    }

    private static void InformacoesComplementares(IContainer c, LeitorNfse x)
    {
        var partes = new List<string>();
        void Add(string rotulo, string? valor) { if (!string.IsNullOrWhiteSpace(valor)) partes.Add($"{rotulo} {valor}"); }
        var totais = TotaisAproximados(x);
        var infCont = x.Dps("serv/infoCompl/xInfComp");

        Add("NFS-e Subst.:", x.Dps("subst/chSubstda"));
        Add("Doc. Ref.:", x.Dps("serv/infoCompl/docRef"));
        Add("Cod. Evt.:", x.Dps("serv/atvEvento/idAtvEvt"));
        Add("Doc. Tec.:", x.Dps("serv/infoCompl/idDocTec"));
        Add("Núm. Ped.:", x.Dps("serv/infoCompl/xPed"));
        Add("Item Ped.:", x.Dps("serv/infoCompl/gItemPed/xItemPed"));
        Add("Inf. A. T. Mun.:", x.Nfse("xOutInf"));
        var resto = string.Join(" | ", partes);
        if (infCont is not null)
        {
            var max = Math.Max(0, 1997 - resto.Length - 20);
            partes.Insert(0, "Inf. Cont.: " + Limitar(infCont, max));
        }
        var texto = string.Join(" | ", partes);

        c.Column(col =>
        {
            col.Item().Background(Cinza).BorderBottom(0.5f).PaddingHorizontal(2).PaddingVertical(1)
                .Text("INFORMAÇÕES COMPLEMENTARES").FontFamily(FonteTitulo).Bold().FontSize(7);
            col.Item().MinHeight(1.2f, Unit.Centimetre).PaddingHorizontal(2).PaddingVertical(2).Column(cc =>
            {
                if (texto.Length > 0) cc.Item().Text(texto);
                cc.Item().Text(totais);
            });
        });
    }

    private static string TotaisAproximados(LeitorNfse x)
    {
        const string tt = "valores/trib/totTrib/";
        if (x.Dps(tt + "pTotTribSN") is { } sn) return $"Alíquota no Simples Nacional: {Percentual(sn)}";
        const string lei = "Totais Aproximados dos Tributos cfe. Lei nº 12.741/2012: ";
        if (x.Dps(tt + "vTotTrib") is not null)
            return lei + $"Federais: {Moeda(x.Dps(tt + "vTotTrib/vTotTribFed"))} ; Estaduais: {Moeda(x.Dps(tt + "vTotTrib/vTotTribEst"))} ; " +
                   $"Municipais: {Moeda(x.Dps(tt + "vTotTrib/vTotTribMun"))}";
        if (x.Dps(tt + "pTotTrib") is not null)
            return lei + $"Federais: {Percentual(x.Dps(tt + "pTotTrib/pTotTribFed"))} ; Estaduais: {Percentual(x.Dps(tt + "pTotTrib/pTotTribEst"))} ; " +
                   $"Municipais: {Percentual(x.Dps(tt + "pTotTrib/pTotTribMun"))}";
        return lei + "não informados";
    }

    // ── Primitivas de leiaute ─────────────────────────────────────────

    /// <summary>Bloco em grade de 4 colunas (5,09 cm cada na NT), linhas divisórias de 0,5 pt.</summary>
    private static void Grade(IContainer c, Action<TableDescriptor> conteudo) =>
        c.BorderBottom(0.5f).Table(t =>
        {
            t.ColumnsDefinition(d => { d.RelativeColumn(); d.RelativeColumn(); d.RelativeColumn(); d.RelativeColumn(); });
            conteudo(t);
        });

    private static void Titulo(TableDescriptor t, string titulo) =>
        t.Cell().Background(Cinza).MinHeight(0.63f, Unit.Centimetre).PaddingHorizontal(2).AlignMiddle()
            .Text(titulo).FontFamily(FonteTitulo).Bold().FontSize(7);

    private static void Campo(TableDescriptor t, string rotulo, string? valor, uint colunas = 1, bool fundo = false)
    {
        IContainer cell = t.Cell().ColumnSpan(colunas);
        if (fundo) cell = cell.Background(Cinza);
        cell.MinHeight(0.63f, Unit.Centimetre).PaddingHorizontal(2).PaddingVertical(1).Column(col =>
        {
            if (rotulo.Length > 0) col.Item().Text(rotulo).FontFamily(FonteTitulo).Bold().FontSize(6);
            col.Item().Text(string.IsNullOrWhiteSpace(valor) ? "-" : valor);
        });
    }

    private static void CampoId(IContainer c, string rotulo, string? valor) =>
        c.MinHeight(0.67f, Unit.Centimetre).PaddingHorizontal(2).PaddingVertical(1).Column(col =>
        {
            col.Item().Text(rotulo).FontFamily(FonteTitulo).Bold().FontSize(7);
            col.Item().Text(string.IsNullOrWhiteSpace(valor) ? "-" : valor);
        });

    private static void Aviso(IContainer c, string texto) =>
        c.BorderBottom(0.5f).Background(Cinza).MinHeight(0.32f, Unit.Centimetre).PaddingHorizontal(2).PaddingVertical(1)
            .Text(texto).FontFamily(FonteTitulo).Bold().FontSize(7);

    // ── Endereços e formatação ────────────────────────────────────────

    private sealed record Endereco_(string? Municipio, string? IbgeCep, string? Linha);

    private static Endereco_? Endereco(LeitorNfse x, string grupo, bool noNfse = false)
    {
        Func<string, string?> v = noNfse ? x.Nfse : x.Dps;
        var b = grupo + "/";
        var (nac, ext) = noNfse ? (b + "enderNac/", b + "enderExt/") : (b + "end/endNac/", b + "end/endExt/");
        var logr = noNfse ? b + "enderNac/" : b + "end/";
        if (v(noNfse ? b + "enderNac" : b + "end") is null && v(ext) is null) return null;

        string? municipio, ibgeCep;
        if (v(ext + "xCidade") is { } cidade)
        {
            municipio = Juntar(" / ", cidade, v(ext + "xEstProvReg"));
            ibgeCep = Juntar(" / ", v(ext + "cPais"), v(ext + "cEndPost"));
        }
        else
        {
            var cMun = v(nac + "cMun");
            var nome = cMun is null ? null : x.NomeMunicipio(cMun);
            municipio = Juntar(" / ", nome ?? cMun, v(nac + "UF") ?? Uf(cMun));
            ibgeCep = Juntar(" / ", cMun, Cep(v(nac + "CEP")));
        }
        var linha = Juntar(", ", v(logr + "xLgr"), v(logr + "nro"), v(logr + "xCpl"), v(logr + "xBairro"));
        return new(municipio, ibgeCep, linha);
    }

    private static readonly Dictionary<string, string> UfPorCodigo = new()
    {
        ["11"] = "RO", ["12"] = "AC", ["13"] = "AM", ["14"] = "RR", ["15"] = "PA", ["16"] = "AP", ["17"] = "TO",
        ["21"] = "MA", ["22"] = "PI", ["23"] = "CE", ["24"] = "RN", ["25"] = "PB", ["26"] = "PE", ["27"] = "AL",
        ["28"] = "SE", ["29"] = "BA", ["31"] = "MG", ["32"] = "ES", ["33"] = "RJ", ["35"] = "SP", ["41"] = "PR",
        ["42"] = "SC", ["43"] = "RS", ["50"] = "MS", ["51"] = "MT", ["52"] = "GO", ["53"] = "DF",
    };

    /// <summary>UF pelos 2 primeiros dígitos do código IBGE do município.</summary>
    public static string? Uf(string? codigoIbge) =>
        codigoIbge is { Length: >= 2 } && UfPorCodigo.TryGetValue(codigoIbge[..2], out var uf) ? uf : null;

    private static string? Documento(string? d) => d?.Length switch
    {
        14 when d.All(char.IsDigit) => Convert.ToUInt64(d).ToString(@"00\.000\.000\/0000\-00", Br),
        11 when d.All(char.IsDigit) => Convert.ToUInt64(d).ToString(@"000\.000\.000\-00", Br),
        _ => d,
    };

    private static string? Cep(string? c) => c is { Length: 8 } ? $"{c[..2]}.{c[2..5]}-{c[5..]}" : c;

    private static string? Moeda(string? v) =>
        decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? "R$ " + d.ToString("N2", Br) : null;

    private static string? Percentual(string? v) =>
        decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d.ToString("N2", Br) + "%" : null;

    private static string? Soma(params string?[] valores) => Soma(valores, absoluto: false);

    private static string? Soma(string? a, string? b, string? c, string? d, string? e, string? f, bool absoluto) =>
        Soma([a, b, c, d, e, f], absoluto);

    private static string? Soma(string?[] valores, bool absoluto)
    {
        var lidos = valores.Select(v => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : (decimal?)null)
            .Where(d => d is not null).ToList();
        if (lidos.Count == 0) return null;
        var s = lidos.Sum()!.Value;
        return (absoluto ? Math.Abs(s) : s).ToString(CultureInfo.InvariantCulture);
    }

    private static string? Data(string? v) =>
        DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("dd/MM/yyyy", Br) : v;

    /// <summary>Data/hora no fuso informado no XML (não converte para o fuso da estação).</summary>
    private static string? DataHora(string? v) =>
        DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("dd/MM/yyyy HH:mm:ss", Br) : v;

    private static string? Juntar(string sep, params string?[] partes)
    {
        var ok = partes.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        return ok.Length == 0 ? null : string.Join(sep, ok);
    }

    private static string? Limitar(string? s, int max) =>
        s is null || s.Length <= max ? s : s[..Math.Max(0, max - 3)].TrimEnd() + "...";

    // ── Leitura do XML ────────────────────────────────────────────────

    private sealed class LeitorNfse
    {
        private readonly XmlElement _inf;
        private readonly XmlElement? _dps;
        private readonly XmlNamespaceManager _ns;
        private readonly Func<string, string?>? _nomeMunicipio;
        private readonly Dictionary<string, string> _municipiosXml = [];

        public LeitorNfse(string xml, Func<string, string?>? nomeMunicipio)
        {
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            _ns = new XmlNamespaceManager(doc.NameTable);
            _ns.AddNamespace("n", DpsXmlBuilder.Namespace);
            _inf = doc.SelectSingleNode("//n:infNFSe", _ns) as XmlElement
                   ?? throw new InvalidOperationException("XML não é de uma NFS-e autorizada (infNFSe ausente).");
            _dps = _inf.SelectSingleNode("n:DPS/n:infDPS", _ns) as XmlElement;
            _nomeMunicipio = nomeMunicipio;
            Chave = _inf.GetAttribute("Id") is { Length: > 3 } id && id.StartsWith("NFS") ? id[3..] : _inf.GetAttribute("Id");

            // O XML traz o nome de alguns municípios: usa antes de consultar fora.
            Guardar(Dps("cLocEmi"), Nfse("xLocEmi"));
            Guardar(Nfse("emit/enderNac/cMun"), Nfse("xLocEmi"));
            Guardar(Dps("serv/locPrest/cLocPrestacao"), Nfse("xLocPrestacao"));
            Guardar(Nfse("cLocIncid"), Nfse("xLocIncid"));
        }

        public string Chave { get; }

        public string? Nfse(string caminho) => Ler(_inf, caminho);
        public string? Dps(string caminho) => _dps is null ? null : Ler(_dps, caminho);

        public string? NomeMunicipio(string codigo) =>
            _municipiosXml.TryGetValue(codigo, out var n) ? n : _nomeMunicipio?.Invoke(codigo);

        private void Guardar(string? codigo, string? nome)
        {
            if (codigo is not null && nome is not null) _municipiosXml.TryAdd(codigo, nome);
        }

        private string? Ler(XmlElement raiz, string caminho)
        {
            var xpath = string.Join("/", caminho.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => "n:" + p));
            var no = raiz.SelectSingleNode(xpath, _ns);
            if (no is null) return null;
            if (no.HasChildNodes && no.ChildNodes.OfType<XmlElement>().Any()) return no.Name; // grupo presente
            var t = no.InnerText.Trim();
            return t.Length == 0 ? null : t;
        }
    }
}
