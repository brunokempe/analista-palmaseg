using AnalistaPalmaseg.Core.Data;
using AnalistaPalmaseg.Core.Models;
using AnalistaPalmaseg.Core.Utils;
using Microsoft.EntityFrameworkCore;

namespace AnalistaPalmaseg.Core.Services.Nfse;

/// <summary>Cadastros usados na emissão: serviços do emissor e tomadores (PF/PJ).</summary>
public class CadastroNfseService(IDbContextFactory<AppDbContext> contextFactory)
{
    // ── Serviços ──────────────────────────────────────────────────────

    public async Task<List<ServicoNfse>> GetServicosAsync(int emissorId, bool somenteAtivos = false)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.ServicosNfse.AsNoTracking().Where(s => s.EmissorId == emissorId);
        if (somenteAtivos) q = q.Where(s => s.Ativo);
        return await q.OrderBy(s => s.Nome).ToListAsync();
    }

    public async Task<ServicoNfse> SalvarServicoAsync(ServicoNfse servico)
    {
        servico.CodigoTributacaoNacional = DocumentoFiscal.SomenteDigitos(servico.CodigoTributacaoNacional);
        servico.CodigoTributacaoMunicipal = Vazio(DocumentoFiscal.SomenteDigitos(servico.CodigoTributacaoMunicipal));
        servico.CodigoNbs = Vazio(DocumentoFiscal.SomenteDigitos(servico.CodigoNbs));
        servico.Nome = servico.Nome.Trim();
        servico.DescricaoPadrao = servico.DescricaoPadrao.Trim();

        if (servico.EmissorId == 0) throw new InvalidOperationException("Selecione o emissor do serviço.");
        if (servico.Nome.Length == 0) throw new InvalidOperationException("Informe o nome do serviço.");
        if (servico.CodigoTributacaoNacional.Length != 6)
            throw new InvalidOperationException("Código de tributação nacional deve ter 6 dígitos (ex.: 100102 = corretagem de seguros).");
        if (servico.CodigoTributacaoMunicipal is { Length: not 3 })
            throw new InvalidOperationException("Código de tributação municipal deve ter 3 dígitos.");
        if (servico.CodigoNbs is { Length: not 9 })
            throw new InvalidOperationException("Código NBS deve ter 9 dígitos.");
        if (servico.DescricaoPadrao.Length > 2000)
            throw new InvalidOperationException("A descrição padrão pode ter até 2000 caracteres.");

        await using var ctx = await contextFactory.CreateDbContextAsync();
        if (servico.Id == 0) ctx.ServicosNfse.Add(servico);
        else
        {
            var atual = await ctx.ServicosNfse.FindAsync(servico.Id)
                ?? throw new InvalidOperationException("Serviço não encontrado.");
            ctx.Entry(atual).CurrentValues.SetValues(servico);
        }
        await ctx.SaveChangesAsync();
        return servico;
    }

    public async Task ExcluirServicoAsync(int id)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        if (await ctx.NotasFiscaisServico.AnyAsync(n => n.ServicoId == id))
            throw new InvalidOperationException("Serviço já usado em notas: desative-o em vez de excluir.");
        var s = await ctx.ServicosNfse.FindAsync(id);
        if (s is null) return;
        ctx.ServicosNfse.Remove(s);
        await ctx.SaveChangesAsync();
    }

    // ── Tomadores ─────────────────────────────────────────────────────

    public async Task<List<Tomador>> GetTomadoresAsync(string? busca = null, int limite = 500)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var q = ctx.Tomadores.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(busca))
        {
            var termo = busca.Trim();
            var digitos = DocumentoFiscal.SomenteDigitos(termo);
            q = digitos.Length >= 3
                ? q.Where(t => t.Documento.Contains(digitos) || EF.Functions.ILike(t.Nome, $"%{termo}%"))
                : q.Where(t => EF.Functions.ILike(t.Nome, $"%{termo}%"));
        }
        return await q.OrderBy(t => t.Nome).Take(limite).ToListAsync();
    }

    public async Task<Tomador?> GetTomadorPorDocumentoAsync(string documento)
    {
        var d = DocumentoFiscal.SomenteDigitos(documento);
        await using var ctx = await contextFactory.CreateDbContextAsync();
        return await ctx.Tomadores.AsNoTracking().FirstOrDefaultAsync(t => t.Documento == d);
    }

    public async Task<Tomador> SalvarTomadorAsync(Tomador tomador)
    {
        Normalizar(tomador);
        Validar(tomador);

        await using var ctx = await contextFactory.CreateDbContextAsync();
        if (await ctx.Tomadores.AnyAsync(t => t.Documento == tomador.Documento && t.Id != tomador.Id))
            throw new InvalidOperationException("Já existe um tomador com este CPF/CNPJ.");

        await VincularAsync(ctx, tomador);
        if (tomador.Id == 0)
        {
            tomador.CriadoEm = DateTime.Now;
            ctx.Tomadores.Add(tomador);
        }
        else
        {
            var atual = await ctx.Tomadores.FindAsync(tomador.Id)
                ?? throw new InvalidOperationException("Tomador não encontrado.");
            ctx.Entry(atual).CurrentValues.SetValues(tomador);
            atual.AtualizadoEm = DateTime.Now;
        }
        await ctx.SaveChangesAsync();
        return tomador;
    }

    /// <summary>
    /// Cadastro automático (importação, API): cria o tomador se o documento é novo; se já existe,
    /// só completa campos vazios — nunca sobrescreve o que o usuário editou.
    /// </summary>
    public async Task<Tomador> GarantirTomadorAsync(Tomador dados)
    {
        Normalizar(dados);
        Validar(dados);

        await using var ctx = await contextFactory.CreateDbContextAsync();
        var atual = await ctx.Tomadores.FirstOrDefaultAsync(t => t.Documento == dados.Documento);
        if (atual is null)
        {
            dados.Id = 0;
            dados.Origem = OrigemTomador.Automatica;
            dados.CriadoEm = DateTime.Now;
            await VincularAsync(ctx, dados);
            ctx.Tomadores.Add(dados);
            await ctx.SaveChangesAsync();
            return dados;
        }

        atual.Email ??= dados.Email;
        atual.Telefone ??= dados.Telefone;
        atual.Cep ??= dados.Cep;
        atual.Logradouro ??= dados.Logradouro;
        atual.Numero ??= dados.Numero;
        atual.Complemento ??= dados.Complemento;
        atual.Bairro ??= dados.Bairro;
        atual.CodigoMunicipioIbge ??= dados.CodigoMunicipioIbge;
        atual.Municipio ??= dados.Municipio;
        atual.Uf ??= dados.Uf;
        if (ctx.Entry(atual).State == EntityState.Modified) atual.AtualizadoEm = DateTime.Now;
        await ctx.SaveChangesAsync();
        return atual;
    }

    /// <summary>Monta um tomador PF a partir do cadastro de Clientes (CPF), se existir.</summary>
    public async Task<Tomador?> TomadorDoClienteAsync(string cpf)
    {
        var d = DocumentoFiscal.SomenteDigitos(cpf);
        var formatado = DocumentoFiscal.Formatar(d); // o cadastro de clientes guarda o CPF como veio da planilha
        await using var ctx = await contextFactory.CreateDbContextAsync();
        var c = await ctx.Clientes.AsNoTracking().FirstOrDefaultAsync(x => x.Cpf == d || x.Cpf == formatado);
        if (c is null) return null;
        return new Tomador
        {
            TipoPessoa = d.Length == 14 ? TipoPessoa.Juridica : TipoPessoa.Fisica,
            Documento = d,
            Nome = c.Nome,
            Email = c.Email1,
            Telefone = string.Concat(c.Prefixo1, c.Telefone1),
            Cep = c.Cep,
            Logradouro = c.Endereco,
            Numero = c.NumeroEndereco,
            Complemento = c.Complemento,
            Bairro = c.Bairro,
            Municipio = c.Cidade,
            Uf = c.Estado,
            ClienteId = c.Id,
        };
    }

    public async Task ExcluirTomadorAsync(int id)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync();
        if (await ctx.NotasFiscaisServico.AnyAsync(n => n.TomadorId == id))
            throw new InvalidOperationException("Tomador já usado em notas: não pode ser excluído.");
        var t = await ctx.Tomadores.FindAsync(id);
        if (t is null) return;
        ctx.Tomadores.Remove(t);
        await ctx.SaveChangesAsync();
    }

    // ── Regras ────────────────────────────────────────────────────────

    public static void Normalizar(Tomador t)
    {
        t.Documento = DocumentoFiscal.SomenteDigitos(t.Documento);
        t.TipoPessoa = t.Documento.Length == 14 ? TipoPessoa.Juridica : TipoPessoa.Fisica;
        t.Nome = t.Nome.Trim();
        t.Email = Vazio(t.Email?.Trim());
        t.Telefone = Vazio(DocumentoFiscal.SomenteDigitos(t.Telefone));
        t.Cep = Vazio(DocumentoFiscal.SomenteDigitos(t.Cep));
        t.CodigoMunicipioIbge = Vazio(DocumentoFiscal.SomenteDigitos(t.CodigoMunicipioIbge));
        t.Logradouro = Vazio(t.Logradouro?.Trim());
        t.Numero = Vazio(t.Numero?.Trim());
        t.Complemento = Vazio(t.Complemento?.Trim());
        t.Bairro = Vazio(t.Bairro?.Trim());
        t.Municipio = Vazio(t.Municipio?.Trim());
        t.Uf = Vazio(t.Uf?.Trim().ToUpperInvariant());
    }

    public static void Validar(Tomador t)
    {
        var ok = t.TipoPessoa == TipoPessoa.Juridica
            ? DocumentoFiscal.CnpjValido(t.Documento)
            : DocumentoFiscal.CpfValido(t.Documento);
        if (!ok) throw new InvalidOperationException($"CPF/CNPJ do tomador inválido: {t.Documento}.");
        if (t.Nome.Length == 0) throw new InvalidOperationException("Informe o nome do tomador.");
        if (t.Nome.Length > 300) throw new InvalidOperationException("Nome do tomador com mais de 300 caracteres.");
        if (t.CodigoMunicipioIbge is { Length: not 7 })
            throw new InvalidOperationException("Código IBGE do município do tomador deve ter 7 dígitos.");
        if (t.Cep is { Length: not 8 }) throw new InvalidOperationException("CEP do tomador deve ter 8 dígitos.");
    }

    private static async Task VincularAsync(AppDbContext ctx, Tomador t)
    {
        if (t.TipoPessoa == TipoPessoa.Fisica && t.ClienteId is null)
        {
            var formatado = DocumentoFiscal.Formatar(t.Documento);
            t.ClienteId = await ctx.Clientes.Where(c => c.Cpf == t.Documento || c.Cpf == formatado)
                .Select(c => (int?)c.Id).FirstOrDefaultAsync();
        }
        if (t.TipoPessoa == TipoPessoa.Juridica && t.SeguradoraId is null)
            t.SeguradoraId = await ctx.Seguradoras.Where(s => s.Cnpj == t.Documento).Select(s => (int?)s.Id).FirstOrDefaultAsync();
    }

    private static string? Vazio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
