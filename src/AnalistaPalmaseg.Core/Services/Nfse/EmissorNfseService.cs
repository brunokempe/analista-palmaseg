using System.Security.Cryptography.X509Certificates;
using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Utils;
using Microsoft.EntityFrameworkCore;

namespace AnalistaPalmaseg.Core.Services.Nfse;

public record ItemChecklist(string Descricao, bool Ok, string? Detalhe = null);

public record ChecklistAtivacao(int EmissorId, IReadOnlyList<ItemChecklist> Itens)
{
    public bool Liberado => Itens.All(i => i.Ok);
}

/// <summary>Cadastro e ativação dos CNPJs emissores: dados fiscais, certificado A1 e alíquota mensal.</summary>
public class EmissorNfseService(IDbContextFactory<AppDbContext> contextFactory, ProtetorSegredos protetor)
{
    public async Task<List<EmissorNfse>> GetTodosAsync(bool somenteAtivos = false)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.EmissoresNfse.AsNoTracking().Include(e => e.Certificado).AsQueryable();
        if (somenteAtivos) q = q.Where(e => e.Ativo);
        var lista = await q.OrderBy(e => e.RazaoSocial).ToListAsync();
        // Não deixa o segredo cifrado circular pela UI.
        foreach (var e in lista.Where(e => e.Certificado is not null))
        {
            e.Certificado!.PfxCifrado = [];
            e.Certificado.SenhaCifrada = [];
        }
        return lista;
    }

    public async Task<EmissorNfse> SalvarAsync(EmissorNfse emissor, string? usuario = null)
    {
        emissor.Cnpj = DocumentoFiscal.SomenteDigitos(emissor.Cnpj);
        emissor.CodigoMunicipioIbge = DocumentoFiscal.SomenteDigitos(emissor.CodigoMunicipioIbge);
        emissor.Cep = NullSeVazio(DocumentoFiscal.SomenteDigitos(emissor.Cep));
        emissor.InscricaoMunicipal = NullSeVazio(emissor.InscricaoMunicipal?.Trim());
        emissor.SerieDps = DocumentoFiscal.SomenteDigitos(emissor.SerieDps);

        if (!DocumentoFiscal.CnpjValido(emissor.Cnpj))
            throw new InvalidOperationException("CNPJ do emissor inválido.");
        if (string.IsNullOrWhiteSpace(emissor.RazaoSocial))
            throw new InvalidOperationException("Informe a razão social.");
        if (emissor.CodigoMunicipioIbge.Length != 7)
            throw new InvalidOperationException("Código IBGE do município deve ter 7 dígitos.");
        if (emissor.SerieDps.Length is 0 or > 5)
            throw new InvalidOperationException("Série da DPS deve ter de 1 a 5 dígitos.");
        if (emissor.ProximoNumeroDps < 1)
            throw new InvalidOperationException("Próximo número da DPS deve ser maior que zero.");

        await using var ctx = await contextFactory.CreateDbContextAsync();

        if (await ctx.EmissoresNfse.AnyAsync(e => e.Cnpj == emissor.Cnpj && e.Id != emissor.Id))
            throw new InvalidOperationException("Já existe um emissor com este CNPJ.");

        if (emissor.Ativo)
        {
            var ativos = await ctx.EmissoresNfse.CountAsync(e => e.Ativo && e.Id != emissor.Id);
            if (ativos >= NfseRegras.LimiteEmissores)
                throw new InvalidOperationException(
                    $"O plano permite até {NfseRegras.LimiteEmissores} CNPJs emissores ativos.");
        }

        if (emissor.Id == 0)
        {
            emissor.CriadoEm = DateTime.Now;
            emissor.Certificado = null;
            ctx.EmissoresNfse.Add(emissor);
            Auditoria.Registrar(ctx, AcaoAuditoriaNfse.EmissorCriado, usuario,
                $"Emissor cadastrado: {emissor.RazaoSocial} ({Auditoria.Cnpj(emissor.Cnpj)}), ambiente de {(emissor.Ambiente == AmbienteNfse.Producao ? "produção" : "homologação")}.", emissor: emissor);
        }
        else
        {
            var atual = await ctx.EmissoresNfse.FirstOrDefaultAsync(e => e.Id == emissor.Id)
                ?? throw new InvalidOperationException("Emissor não encontrado.");
            if (atual.Cnpj != emissor.Cnpj && await ctx.NotasFiscaisServico.AnyAsync(n => n.EmissorId == emissor.Id))
                throw new InvalidOperationException("Não é possível trocar o CNPJ de um emissor que já tem notas.");
            if (emissor.ProximoNumeroDps < atual.ProximoNumeroDps)
                throw new InvalidOperationException("O próximo número da DPS não pode voltar (evita numeração duplicada).");

            ctx.Entry(atual).CurrentValues.SetValues(emissor);
            var mudancas = ctx.Entry(atual).Properties
                .Where(p => p.IsModified && p.Metadata.Name is not (nameof(EmissorNfse.AtualizadoEm) or nameof(EmissorNfse.CriadoEm)))
                .Select(p => $"{p.Metadata.Name}: {p.OriginalValue ?? "vazio"} → {p.CurrentValue ?? "vazio"}")
                .ToList();
            atual.AtualizadoEm = DateTime.Now;
            if (mudancas.Count > 0)
                Auditoria.Registrar(ctx, AcaoAuditoriaNfse.EmissorAlterado, usuario,
                    $"{atual.RazaoSocial}: {string.Join("; ", mudancas)}.", emissor: atual);
        }
        await ctx.SaveChangesAsync();
        return emissor;
    }

    // ── Certificado A1 ────────────────────────────────────────────────

    public async Task<InfoCertificado> SalvarCertificadoAsync(int emissorId, byte[] pfx, string senha, string? usuario)
    {
        var info = CertificadoDigital.Ler(pfx, senha);

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var emissor = await ctx.EmissoresNfse.Include(e => e.Certificado).FirstOrDefaultAsync(e => e.Id == emissorId)
            ?? throw new InvalidOperationException("Emissor não encontrado.");

        if (info.ValidoAte < DateTime.Now)
            throw new InvalidOperationException($"Certificado vencido em {info.ValidoAte:dd/MM/yyyy}.");
        if (info.Cnpj is not null && info.Cnpj[..8] != emissor.Cnpj[..8])
            throw new InvalidOperationException(
                $"O certificado é do CNPJ {DocumentoFiscal.Formatar(info.Cnpj)}, que não pertence ao emissor {DocumentoFiscal.Formatar(emissor.Cnpj)}.");

        var cert = emissor.Certificado ?? new CertificadoEmissor { EmissorId = emissorId };
        cert.PfxCifrado = protetor.Cifrar(pfx);
        cert.SenhaCifrada = protetor.CifrarTexto(senha);
        cert.Titular = info.Titular;
        cert.CnpjCertificado = info.Cnpj;
        cert.Thumbprint = info.Thumbprint;
        cert.ValidoDe = info.ValidoDe;
        cert.ValidoAte = info.ValidoAte;
        cert.CarregadoEm = DateTime.Now;
        cert.CarregadoPor = usuario;
        if (emissor.Certificado is null) ctx.CertificadosEmissor.Add(cert);
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.CertificadoCarregado, usuario,
            $"Certificado A1 de {info.Titular} carregado (válido até {info.ValidoAte:dd/MM/yyyy}, thumbprint {info.Thumbprint}).",
            emissor: emissor);

        await ctx.SaveChangesAsync();
        return info;
    }

    /// <summary>Abre o A1 do emissor para assinar/transmitir. Descarte após o uso.</summary>
    public async Task<X509Certificate2> AbrirCertificadoAsync(int emissorId, CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);
        var cert = await ctx.CertificadosEmissor.AsNoTracking().FirstOrDefaultAsync(c => c.EmissorId == emissorId, ct)
            ?? throw new InvalidOperationException("Emissor sem certificado A1 cadastrado.");
        return CertificadoDigital.Carregar(protetor.Decifrar(cert.PfxCifrado), protetor.DecifrarTexto(cert.SenhaCifrada));
    }

    // ── Alíquota mensal ───────────────────────────────────────────────

    public async Task<List<AliquotaMensal>> GetAliquotasAsync(int emissorId)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.AliquotasMensais.AsNoTracking()
            .Where(a => a.EmissorId == emissorId)
            .OrderByDescending(a => a.Ano).ThenByDescending(a => a.Mes)
            .ToListAsync();
    }

    public async Task<AliquotaMensal?> GetAliquotaAsync(int emissorId, int ano, int mes)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.AliquotasMensais.AsNoTracking()
            .FirstOrDefaultAsync(a => a.EmissorId == emissorId && a.Ano == ano && a.Mes == mes);
    }

    public async Task SalvarAliquotaAsync(int emissorId, int ano, int mes, decimal aliquotaIss, decimal aliquotaTributos, string? usuario)
    {
        if (mes is < 1 or > 12) throw new InvalidOperationException("Mês inválido.");
        if (aliquotaIss is < 0 or > 5)
            throw new InvalidOperationException("Alíquota de ISS deve estar entre 0% e 5%.");
        if (aliquotaTributos is < 0 or > 100)
            throw new InvalidOperationException("Alíquota de tributos deve estar entre 0% e 100%.");

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var a = await ctx.AliquotasMensais.FirstOrDefaultAsync(x => x.EmissorId == emissorId && x.Ano == ano && x.Mes == mes);
        if (a is null)
        {
            a = new AliquotaMensal { EmissorId = emissorId, Ano = ano, Mes = mes };
            ctx.AliquotasMensais.Add(a);
        }
        a.AliquotaIss = aliquotaIss;
        a.AliquotaTributosSimples = aliquotaTributos;
        a.InformadaEm = DateTime.Now;
        a.InformadaPor = usuario;
        Auditoria.Registrar(ctx, AcaoAuditoriaNfse.AliquotaInformada, usuario,
            $"Alíquota de {mes:00}/{ano}: ISS {aliquotaIss.ToString("0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))}%, " +
            $"tributos {aliquotaTributos.ToString("0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))}%.",
            emissorId: emissorId);
        await ctx.SaveChangesAsync();
    }

    // ── Checklist de ativação ─────────────────────────────────────────

    public async Task<ChecklistAtivacao> GetChecklistAsync(int emissorId, DateTime competencia)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var emissor = await ctx.EmissoresNfse.AsNoTracking().Include(e => e.Certificado)
            .FirstOrDefaultAsync(e => e.Id == emissorId)
            ?? throw new InvalidOperationException("Emissor não encontrado.");

        var itens = new List<ItemChecklist>
        {
            new("Chave mestra da NFS-e configurada", protetor.Configurado,
                protetor.Configurado ? null : "Configure Nfse:ChaveMestra no appsettings.json."),
            new("Dados fiscais (CNPJ, município)",
                DocumentoFiscal.CnpjValido(emissor.Cnpj) && emissor.CodigoMunicipioIbge.Length == 7),
            new("Emissor ativo", emissor.Ativo),
        };

        var c = emissor.Certificado;
        if (c is null)
            itens.Add(new("Certificado A1", false, "Nenhum certificado carregado."));
        else if (c.ValidoAte < DateTime.Now)
            itens.Add(new("Certificado A1", false, $"Vencido em {c.ValidoAte:dd/MM/yyyy}."));
        else
        {
            var dias = (c.ValidoAte - DateTime.Now).Days;
            itens.Add(new("Certificado A1", true,
                dias <= NfseRegras.DiasAvisoVencimentoCertificado
                    ? $"Vence em {dias} dia(s) ({c.ValidoAte:dd/MM/yyyy})."
                    : $"Válido até {c.ValidoAte:dd/MM/yyyy}."));
        }

        var temAliquota = await ctx.AliquotasMensais.AnyAsync(a =>
            a.EmissorId == emissorId && a.Ano == competencia.Year && a.Mes == competencia.Month);
        itens.Add(new($"Alíquota de {competencia:MM/yyyy}", temAliquota,
            temAliquota ? null : "Informe a alíquota do mês para liberar a emissão."));

        var temServico = await ctx.ServicosNfse.AnyAsync(s => s.EmissorId == emissorId && s.Ativo);
        itens.Add(new("Ao menos um serviço cadastrado", temServico));

        return new ChecklistAtivacao(emissorId, itens);
    }

    private static string? NullSeVazio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
