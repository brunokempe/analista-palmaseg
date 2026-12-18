using AnalistaPalmaseg.Core.Services.Nfse;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AnalistaPalmaseg.Core.Tests;

public class ExtratoLeituraTests
{
    static ExtratoLeituraTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable = false;
        QuestPDF.Settings.UseEnvironmentFonts = true;
    }

    private static readonly string[] Titulos =
        ["Segurado", "CPF/CNPJ", "Apólice", "Endosso", "Parcela", "Ramo", "Prêmio", "% Com.", "Comissão", "IRRF", "Líquido"];

    private static readonly string[][] Lancamentos =
    [
        ["FULANO DE TESTE", "529.982.247-25", "0531.12.345678", "0", "1/10", "Auto", "2.000,00", "20,00", "400,00", "6,00", "394,00"],
        ["MARIA DAS GRAÇAS OLIVEIRA", "", "0118.77.000321", "2", "3/12", "Residencial", "1.250,00", "25,00", "312,50", "4,69", "307,81"],
        ["SANTOS (continua)", "", "", "", "", "", "", "", "", "", ""],
        ["EMPRESA XYZ LTDA", "11.222.333/0001-81", "0999.01.000001", "1", "1/1", "Empresarial", "10.000,00", "15,00", "1.500,00", "22,50", "1.477,50"],
        ["BELTRANO ESTORNO", "", "0531.12.111111", "5", "2/10", "Auto", "-100,00", "15,50", "-15,50", "0,00", "-15,50"],
    ];

    /// <summary>Extrato sintético: cabeçalho da seguradora, tabela em duas páginas e linha de total.</summary>
    private static byte[] ExtratoComTabela(string total = "2.197,00") => Document.Create(doc =>
    {
        void Pagina(IEnumerable<string[]> linhas, bool comTotal) => doc.Page(p =>
        {
            p.Size(PageSizes.A4.Landscape());
            p.Margin(20);
            p.DefaultTextStyle(t => t.FontSize(8).FontFamily("Arial"));
            p.Content().Column(c =>
            {
                c.Item().Text("PORTO SEGURO COMPANHIA DE SEGUROS GERAIS  CNPJ: 61.198.164/0001-60").Bold();
                c.Item().Text("Corretora: PALMA & PALMA CORRETORA DE SEGUROS LTDA  CNPJ: 52.356.367/0001-46");
                c.Item().Text("Extrato nº 000123        Data de emissão: 05/12/2026");
                c.Item().Text("Período: 01/11/2026 a 30/11/2026");
                c.Item().PaddingTop(10).Table(t =>
                {
                    t.ColumnsDefinition(d =>
                    {
                        d.RelativeColumn(3); d.RelativeColumn(2); d.RelativeColumn(2); d.RelativeColumn(1); d.RelativeColumn(1);
                        d.RelativeColumn(1.5f); d.RelativeColumn(1.5f); d.RelativeColumn(1); d.RelativeColumn(1.5f); d.RelativeColumn(1); d.RelativeColumn(1.5f);
                    });
                    foreach (var h in Titulos) t.Cell().PaddingVertical(2).Text(h).Bold();
                    foreach (var l in linhas)
                        for (var i = 0; i < l.Length; i++)
                        {
                            var texto = i == 0 && l[0] == "SANTOS (continua)" ? "SANTOS" : l[i];
                            var cel = t.Cell().PaddingVertical(2);
                            if (i >= 6) cel.AlignRight().Text(texto); else cel.Text(texto);
                        }
                    if (comTotal)
                    {
                        t.Cell().Text("TOTAL DE COMISSÕES").Bold();
                        for (var i = 1; i < 11; i++) t.Cell().AlignRight().Text(i == 8 ? total : "");
                    }
                });
            });
        });
        Pagina(Lancamentos.Take(3), comTotal: false);
        Pagina(Lancamentos.Skip(3), comTotal: true);
    }).GeneratePdf();

    [Fact]
    public async Task Le_tabela_com_cabecalho_em_duas_paginas()
    {
        var pdfTeste = ExtratoComTabela();
        if (Environment.GetEnvironmentVariable("EXTRATO_EXEMPLO") is { Length: > 0 } destino) File.WriteAllBytes(destino, pdfTeste);
        var e = await new ExtratorExtratoLocal().LerAsync(pdfTeste);

        Assert.Equal("PORTO SEGURO COMPANHIA DE SEGUROS GERAIS", e.Seguradora);
        Assert.Equal("61198164000160", e.CnpjSeguradora);
        Assert.Equal("000123", e.NumeroExtrato);
        Assert.Equal(new DateTime(2026, 12, 5), e.DataExtrato);
        Assert.Equal(new DateTime(2026, 11, 1), e.PeriodoDe);
        Assert.Equal(new DateTime(2026, 11, 30), e.PeriodoAte);
        Assert.Equal(2197.00m, e.TotalComissaoImpresso);
        Assert.Equal(ExtratorExtratoLocal.NomeLeitor, e.Modelo);

        Assert.Equal(4, e.Linhas.Count);
        var a = e.Linhas[0];
        Assert.Equal("FULANO DE TESTE", a.Segurado);
        Assert.Equal("52998224725", a.Documento);
        Assert.Equal("0531.12.345678", a.Apolice);
        Assert.Equal("1/10", a.Parcela);
        Assert.Equal("Auto", a.Ramo);
        Assert.Equal(2000m, a.Premio);
        Assert.Equal(20m, a.PercentualComissao);
        Assert.Equal(400m, a.ValorComissao); // bruta, não a líquida

        Assert.Equal("MARIA DAS GRAÇAS OLIVEIRA SANTOS", e.Linhas[1].Segurado); // nome quebrado em duas linhas
        Assert.Equal("11222333000181", e.Linhas[2].Documento);
        Assert.Equal(1500m, e.Linhas[2].ValorComissao);
        Assert.Equal(-15.50m, e.Linhas[3].ValorComissao); // estorno
        Assert.Empty(e.Avisos);
    }

    [Fact]
    public async Task Avisa_quando_a_soma_nao_fecha_com_o_total()
    {
        var e = await new ExtratorExtratoLocal().LerAsync(ExtratoComTabela(total: "2.500,00"));
        Assert.Contains(e.Avisos, a => a.Contains("não fecha"));
    }

    [Fact]
    public async Task Sem_cabecalho_le_por_linha_e_avisa()
    {
        var pdf = Document.Create(doc => doc.Page(p =>
        {
            p.Margin(30);
            p.Content().Column(c =>
            {
                c.Item().Text("ALLIANZ SEGUROS S.A.");
                c.Item().Text("FULANO DE TESTE 0531.12.345678 2.000,00 400,00");
                c.Item().Text("CICLANO DA SILVA 0531.12.999999 1.000,00 150,25");
            });
        })).GeneratePdf();

        var e = await new ExtratorExtratoLocal().LerAsync(pdf);
        Assert.Equal(2, e.Linhas.Count);
        Assert.Equal("FULANO DE TESTE", e.Linhas[0].Segurado);
        Assert.Equal(400m, e.Linhas[0].ValorComissao);
        Assert.Equal(150.25m, e.Linhas[1].ValorComissao);
        Assert.Contains(e.Avisos, a => a.Contains("cabeçalho"));
    }

    [Fact]
    public async Task Pdf_sem_texto_explica_que_parece_escaneado()
    {
        var pdf = Document.Create(doc => doc.Page(p => p.Content().Height(200).Width(200).Background(Colors.Grey.Lighten2))).GeneratePdf();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new ExtratorExtratoLocal().LerAsync(pdf));
        Assert.Contains("escaneado", ex.Message);
    }

    [Fact]
    public async Task Recusa_arquivo_que_nao_e_pdf()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new ExtratorExtratoLocal().LerAsync("nao sou pdf"u8.ToArray()));
        Assert.Contains("PDF", ex.Message);
    }

    [Theory]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("R$ 1.234,56", 1234.56)]
    [InlineData("-15,50", -15.50)]
    [InlineData("15,50-", -15.50)]
    [InlineData("(15,50)", -15.50)]
    [InlineData("0,00", 0)]
    public void Le_valores_em_reais(string texto, double esperado) =>
        Assert.Equal((decimal)esperado, ExtratorExtratoLocal.Dinheiro(texto));

    [Theory]
    [InlineData("0531.12.345678")]
    [InlineData("1/10")]
    [InlineData("Auto")]
    public void Nao_confunde_outros_campos_com_valor(string texto) => Assert.Null(ExtratorExtratoLocal.Dinheiro(texto));

    [Theory]
    [InlineData("Porto Seguro Cia. de Seguros Gerais", "PORTO")]
    [InlineData("ALLIANZ SEGUROS S.A.", "ALLIANZ")]
    [InlineData("Zurich Minas Brasil Seguros S/A", "ZURICH MINAS BRASIL")]
    [InlineData("  José da Silva ", "JOSE SILVA")]
    public void Normaliza_nomes(string nome, string esperado) =>
        Assert.Equal(esperado, ImportacaoExtratoService.NomeNormalizado(nome));
}
