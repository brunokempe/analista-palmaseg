using System.Globalization;
using System.IO.Compression;
using System.Text;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Utils;
using Microsoft.EntityFrameworkCore;

namespace AnalistaPalmaseg.Core.Services.Nfse;

public record PacoteContador(byte[] Zip, string NomeArquivo, int QtdeNotas, int QtdeSemXml, int QtdeSemPdf);

/// <summary>
/// Pacote do mês para o contador: XML de cada NFS-e (autorizadas, canceladas e substituídas),
/// XML dos eventos de cancelamento, DANFSe já guardados e um resumo.csv (abre no Excel).
/// </summary>
public class PacoteContadorService(IDbContextFactory<AppDbContext> contextFactory)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public async Task<PacoteContador> GerarAsync(int emissorId, DateTime competencia, string? usuario)
    {
        var inicio = new DateTime(competencia.Year, competencia.Month, 1);
        var fim = inicio.AddMonths(1);

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var emissor = await ctx.EmissoresNfse.AsNoTracking().FirstOrDefaultAsync(e => e.Id == emissorId)
                      ?? throw new InvalidOperationException("Emissor não encontrado.");
        var notas = await ctx.NotasFiscaisServico.AsNoTracking()
            .Include(n => n.Tomador)
            .Include(n => n.Eventos.Where(ev => ev.Status == StatusEventoNfse.Registrado))
            .Where(n => n.EmissorId == emissorId && n.Competencia >= inicio && n.Competencia < fim
                        && (n.Status == StatusNota.Autorizada || n.Status == StatusNota.Cancelada || n.Status == StatusNota.Substituida))
            .OrderBy(n => n.NumeroDps)
            .AsSplitQuery()
            .ToListAsync();
        if (notas.Count == 0)
            throw new InvalidOperationException($"Nenhuma nota autorizada em {inicio:MM/yyyy} para {emissor.RazaoSocial}.");

        var municipios = await NotaFiscalService.NomesMunicipiosAsync(ctx);
        int semXml = 0, semPdf = 0;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var csv = new StringBuilder();
            csv.AppendLine("Número NFS-e;Chave de acesso;DPS;Autorizada em;Competência;Tomador;CPF/CNPJ;Valor do serviço;Desconto;ISS;ISS retido;Valor líquido;Situação;Referência");
            foreach (var n in notas)
            {
                var nome = $"NFSe_{n.NumeroNfse ?? $"DPS{n.NumeroDps}"}";
                if (n.XmlNfse is { Length: > 0 }) Adicionar(zip, $"xml/{nome}.xml", Encoding.UTF8.GetBytes(n.XmlNfse));
                else semXml++;
                if (n.XmlNfse is { Length: > 0 })
                    Adicionar(zip, $"danfse/{nome}.pdf", GeradorDanfse.Gerar(n.XmlNfse, n.Status, municipios.GetValueOrDefault));
                else semPdf++;
                foreach (var ev in n.Eventos.Where(ev => ev.XmlRetorno is { Length: > 0 }))
                    Adicionar(zip, $"eventos/{nome}_{ev.Tipo}_{ev.NumeroPedido}.xml", Encoding.UTF8.GetBytes(ev.XmlRetorno!));

                csv.AppendLine(string.Join(';',
                    Campo(n.NumeroNfse), Campo(n.ChaveAcesso), Campo($"{n.SerieDps}/{n.NumeroDps}"),
                    Campo(n.DataAutorizacao?.ToString("dd/MM/yyyy HH:mm", PtBr)), Campo(n.Competencia.ToString("MM/yyyy", PtBr)),
                    Campo(n.Tomador?.Nome), Campo(DocumentoFiscal.Formatar(n.Tomador?.Documento)),
                    Valor(n.ValorServico), Valor(n.DescontoIncondicionado), Valor(n.ValorIss), n.IssRetido ? "Sim" : "Não",
                    Valor(n.ValorLiquido), Campo(Situacao(n.Status)), Campo(n.ReferenciaExterna)));
            }
            // BOM para o Excel reconhecer os acentos.
            Adicionar(zip, "resumo.csv", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())]);
        }

        var arquivo = $"NFSe_{DocumentoFiscal.SomenteDigitos(emissor.Cnpj)}_{inicio:yyyy-MM}.zip";
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.PacoteContadorGerado, usuario,
            $"Pacote do contador de {inicio:MM/yyyy}: {notas.Count} nota(s)" +
            (semXml > 0 ? $", {semXml} sem XML" : "") + (semPdf > 0 ? $", {semPdf} sem DANFSe guardado" : "") + ".",
            emissorId: emissorId);
        await ctx.SaveChangesAsync();
        return new PacoteContador(ms.ToArray(), arquivo, notas.Count, semXml, semPdf);
    }

    private static void Adicionar(ZipArchive zip, string caminho, byte[] conteudo)
    {
        var entrada = zip.CreateEntry(caminho, CompressionLevel.Optimal);
        using var s = entrada.Open();
        s.Write(conteudo);
    }

    private static string Situacao(StatusNota s) => s switch
    {
        StatusNota.Autorizada => "Autorizada",
        StatusNota.Cancelada => "Cancelada",
        StatusNota.Substituida => "Substituída",
        _ => s.ToString(),
    };

    private static string Valor(decimal v) => v.ToString("N2", PtBr);

    private static string Campo(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        // Evita que o Excel interprete o texto como fórmula.
        if (s[0] is '=' or '+' or '-' or '@') s = "'" + s;
        return s.Contains(';') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }
}
