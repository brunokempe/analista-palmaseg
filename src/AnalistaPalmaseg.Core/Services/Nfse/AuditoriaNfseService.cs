using System.Globalization;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Utils;
using Microsoft.EntityFrameworkCore;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Grava linhas de auditoria no mesmo contexto (e transação) da ação auditada.</summary>
public static class Auditoria
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static void Registrar(AppDbContext ctx, AcaoAuditoriaNfse acao, string? usuario, string descricao,
        EmissorNfse? emissor = null, int? emissorId = null, NotaFiscalServico? nota = null)
    {
        var linha = new AuditoriaNfse
        {
            Quando = DateTime.Now,
            Usuario = string.IsNullOrWhiteSpace(usuario) ? null : usuario.Trim(),
            Acao = acao,
            Descricao = descricao.Length > 1000 ? descricao[..1000] : descricao,
        };
        // Navegação para entidades novas (ainda sem Id): o EF preenche a FK ao salvar.
        if (emissor is not null && ctx.Entry(emissor).State != EntityState.Detached) linha.Emissor = emissor;
        else linha.EmissorId = emissor?.Id ?? emissorId ?? nota?.EmissorId;
        if (nota is not null)
        {
            if (ctx.Entry(nota).State != EntityState.Detached) linha.Nota = nota;
            else linha.NotaId = nota.Id;
            linha.EmissorId ??= nota.EmissorId == 0 ? null : nota.EmissorId;
        }
        ctx.AuditoriasNfse.Add(linha);
    }

    public static string Moeda(decimal valor) => valor.ToString("C2", PtBr);
    /// <summary>CPF ou CNPJ formatado.</summary>
    public static string Cnpj(string documento) => DocumentoFiscal.Formatar(documento);

    public static string TextoAcao(AcaoAuditoriaNfse acao) => acao switch
    {
        AcaoAuditoriaNfse.NotaEnviada => "Nota enviada",
        AcaoAuditoriaNfse.NotaCorrigida => "Nota corrigida e reenviada",
        AcaoAuditoriaNfse.SubstitutaEnviada => "Substituta enviada",
        AcaoAuditoriaNfse.CancelamentoPedido => "Cancelamento pedido",
        AcaoAuditoriaNfse.NotaCancelada => "Nota cancelada",
        AcaoAuditoriaNfse.CancelamentoRecusado => "Cancelamento recusado",
        AcaoAuditoriaNfse.EmissorCriado => "Emissor cadastrado",
        AcaoAuditoriaNfse.EmissorAlterado => "Emissor alterado",
        AcaoAuditoriaNfse.CertificadoCarregado => "Certificado carregado",
        AcaoAuditoriaNfse.AliquotaInformada => "Alíquota informada",
        AcaoAuditoriaNfse.AcessoConcedido => "Acesso concedido",
        AcaoAuditoriaNfse.AcessoRevogado => "Acesso revogado",
        AcaoAuditoriaNfse.ExtratoImportado => "Extrato importado",
        AcaoAuditoriaNfse.ExtratoEmitido => "Extrato emitido",
        AcaoAuditoriaNfse.ExtratoDescartado => "Extrato descartado",
        AcaoAuditoriaNfse.PacoteContadorGerado => "Pacote do contador",
        AcaoAuditoriaNfse.ChaveApiCriada => "Chave de API criada",
        AcaoAuditoriaNfse.ChaveApiRevogada => "Chave de API revogada",
        AcaoAuditoriaNfse.WebhookSalvo => "Webhook salvo",
        AcaoAuditoriaNfse.WebhookExcluido => "Webhook excluído",
        AcaoAuditoriaNfse.RecebimentoMarcado => "Recebimento marcado",
        AcaoAuditoriaNfse.RecebimentoDesfeito => "Recebimento desfeito",
        AcaoAuditoriaNfse.ExtratoBancarioImportado => "Extrato bancário importado",
        _ => acao.ToString(),
    };
}

public record FiltroAuditoria(
    int? EmissorId = null,
    DateTime? De = null,
    DateTime? Ate = null,
    string? Usuario = null,
    AcaoAuditoriaNfse? Acao = null,
    int? NotaId = null,
    int Limite = 2000);

public record LinhaAuditoria(
    long Id, DateTime Quando, string? Usuario, AcaoAuditoriaNfse Acao, string Descricao,
    int? EmissorId, string? Emissor, int? NotaId)
{
    public string AcaoTexto => Auditoria.TextoAcao(Acao);
}

public class AuditoriaNfseService(IDbContextFactory<AppDbContext> contextFactory)
{
    public async Task<List<LinhaAuditoria>> BuscarAsync(FiltroAuditoria f)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.AuditoriasNfse.AsNoTracking();
        if (f.EmissorId is { } e) q = q.Where(a => a.EmissorId == e);
        if (f.De is { } de) q = q.Where(a => a.Quando >= de.Date);
        if (f.Ate is { } ate) q = q.Where(a => a.Quando < ate.Date.AddDays(1));
        if (!string.IsNullOrWhiteSpace(f.Usuario)) q = q.Where(a => a.Usuario != null && EF.Functions.ILike(a.Usuario, $"%{f.Usuario.Trim()}%"));
        if (f.Acao is { } acao) q = q.Where(a => a.Acao == acao);
        if (f.NotaId is { } n) q = q.Where(a => a.NotaId == n);
        return await q.OrderByDescending(a => a.Quando).ThenByDescending(a => a.Id).Take(f.Limite)
            .Select(a => new LinhaAuditoria(a.Id, a.Quando, a.Usuario, a.Acao, a.Descricao,
                a.EmissorId, a.Emissor != null ? a.Emissor.RazaoSocial : null, a.NotaId))
            .ToListAsync();
    }
}
