using AnalistaPalmaseg.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AnalistaPalmaseg.Core.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Usuario> Usuarios { get; set; }
    public DbSet<Importacao> Importacoes { get; set; }
    public DbSet<Renovacao> Renovacoes { get; set; }
    public DbSet<NovoNegocio> NovosNegocios { get; set; }
    public DbSet<ResultadoMeta> Resultados { get; set; }
    public DbSet<FuncionarioResultado> FuncionariosResultados { get; set; }
    public DbSet<ImportacaoApolice> ImportacoesApolice { get; set; }
    public DbSet<Apolice> Apolices { get; set; }
    public DbSet<RelatorioRenovacao> RelatorioRenovacoes { get; set; }
    public DbSet<Anexo> Anexos { get; set; }
    public DbSet<SeguroNovo> SeguroNovos { get; set; }
    public DbSet<Seguradora> Seguradoras { get; set; }
    public DbSet<MetaSeguradora> MetasSeguradoras { get; set; }
    public DbSet<MetaPremiacao> MetasPremiacao { get; set; }
    public DbSet<MetaCrescimento> MetasCrescimento { get; set; }
    public DbSet<ValorReferencia> ValoresReferencia { get; set; }
    public DbSet<Cliente>                Clientes                { get; set; }
    public DbSet<Lead>                   Leads                   { get; set; }
    public DbSet<DistribuicaoReferencia> DistribuicaoReferencias { get; set; }
    public DbSet<PastaProdutor>           PastasProdutor          { get; set; }
    public DbSet<FavoritoMenu>            FavoritosMenu           { get; set; }

    // NFS-e
    public DbSet<EmissorNfse>        EmissoresNfse        { get; set; }
    public DbSet<CertificadoEmissor> CertificadosEmissor  { get; set; }
    public DbSet<AliquotaMensal>     AliquotasMensais     { get; set; }
    public DbSet<ServicoNfse>        ServicosNfse         { get; set; }
    public DbSet<Tomador>            Tomadores            { get; set; }
    public DbSet<NotaFiscalServico>  NotasFiscaisServico  { get; set; }
    public DbSet<EventoNfse>         EventosNfse          { get; set; }
    public DbSet<ImportacaoExtrato>  ImportacoesExtrato   { get; set; }
    public DbSet<ItemExtrato>        ItensExtrato         { get; set; }
    public DbSet<AcessoNfse>         AcessosNfse          { get; set; }
    public DbSet<AuditoriaNfse>      AuditoriasNfse       { get; set; }
    public DbSet<ChaveApiNfse>       ChavesApiNfse        { get; set; }
    public DbSet<PedidoApiNfse>      PedidosApiNfse       { get; set; }
    public DbSet<WebhookNfse>        WebhooksNfse         { get; set; }
    public DbSet<EntregaWebhookNfse> EntregasWebhookNfse  { get; set; }
    public DbSet<ImportacaoOfx>      ImportacoesOfx       { get; set; }
    public DbSet<LancamentoBancario> LancamentosBancarios { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Importacao>(e =>
        {
            e.HasIndex(x => new { x.Produtor, x.Mes, x.Ano }).IsUnique();
        });

        modelBuilder.Entity<Renovacao>(e =>
        {
            e.Property(x => x.PlBase).HasColumnType("decimal(18,2)");
            e.Property(x => x.Fator).HasColumnType("decimal(10,4)");
            e.Property(x => x.Comissao).HasColumnType("decimal(18,2)");
            e.Property(x => x.NovoPl).HasColumnType("decimal(18,2)");
            e.Property(x => x.NovaComissao).HasColumnType("decimal(18,2)");
            e.Property(x => x.SaldoPl).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<NovoNegocio>(e =>
        {
            e.Property(x => x.Pl).HasColumnType("decimal(18,2)");
            e.Property(x => x.Fator).HasColumnType("decimal(10,4)");
            e.Property(x => x.Comissao).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<ResultadoMeta>(e =>
        {
            e.Property(x => x.Meta).HasColumnType("decimal(18,2)");
            e.Property(x => x.Realizado).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<FuncionarioResultado>(e =>
        {
            e.Property(x => x.Premio).HasColumnType("decimal(18,2)");
            e.Property(x => x.Meta).HasColumnType("decimal(18,2)");
            e.Property(x => x.Comissao).HasColumnType("decimal(18,2)");
            e.Property(x => x.PercentualComissao).HasColumnType("decimal(10,4)");
            e.Ignore(x => x.PercentualAtingimento);
        });

        modelBuilder.Entity<Apolice>(e =>
        {
            e.Property(x => x.Premio).HasColumnType("decimal(18,2)");
            e.Ignore(x => x.DiasParaVencimento);
            e.Ignore(x => x.StatusLabel);
            e.Ignore(x => x.DiasLabel);
        });

        modelBuilder.Entity<RelatorioRenovacao>(e =>
        {
            // CódigoDocumento (não Proposta) é a chave natural: seguradoras às vezes reaproveitam o
            // mesmo número de proposta/apólice em registros diferentes (ex.: renovação de outro item,
            // ou apólices distintas do mesmo cliente), mas o código do documento nunca se repete.
            e.HasIndex(x => x.CodigoDocumento).IsUnique().HasFilter("\"CodigoDocumento\" IS NOT NULL");
            e.Ignore(x => x.DiaDaSemana);
            e.Ignore(x => x.IsChecked);

            foreach (var propertyName in new[]
            {
                nameof(RelatorioRenovacao.Comissao), nameof(RelatorioRenovacao.ComissaoGerada),
                nameof(RelatorioRenovacao.LiquidoFatura), nameof(RelatorioRenovacao.PremioLiquido),
                nameof(RelatorioRenovacao.PremioTotal), nameof(RelatorioRenovacao.TotalFatura),
                nameof(RelatorioRenovacao.ComissaoAdicional), nameof(RelatorioRenovacao.PremioAdicional),
                nameof(RelatorioRenovacao.PremioCusto), nameof(RelatorioRenovacao.Iof),
                nameof(RelatorioRenovacao.ValorParcelas), nameof(RelatorioRenovacao.FranquiaApolice),
                nameof(RelatorioRenovacao.ValorDeterminado), nameof(RelatorioRenovacao.PercentualComissaoMinimo),
                nameof(RelatorioRenovacao.FechamentoPremioLiquido), nameof(RelatorioRenovacao.FechamentoPremioTotal), nameof(RelatorioRenovacao.FechamentoComissao),
                nameof(RelatorioRenovacao.DanosMateriasPremio), nameof(RelatorioRenovacao.DanosMaterialLmi),
                nameof(RelatorioRenovacao.DanosMaterialFranquia), nameof(RelatorioRenovacao.DanosMoraisPremio),
                nameof(RelatorioRenovacao.DanosMoraisLmi), nameof(RelatorioRenovacao.DanosMoraisFranquia),
                nameof(RelatorioRenovacao.DanosCorporaisPremio), nameof(RelatorioRenovacao.DanosCorporaisLmi),
                nameof(RelatorioRenovacao.DanosCorporaisFranquia), nameof(RelatorioRenovacao.AcidentesPassageiroPremio),
                nameof(RelatorioRenovacao.AcidentesPassageiroLmi), nameof(RelatorioRenovacao.AcidentesPassageiroFranquia),
            })
                e.Property(propertyName).HasColumnType("numeric(18,2)");
        });

        modelBuilder.Entity<Anexo>(e =>
        {
            e.HasIndex(x => x.RelatorioRenovacaoId);
        });

        modelBuilder.Entity<SeguroNovo>(e =>
        {
            e.Property(x => x.Pl).HasColumnType("decimal(18,2)");
            e.Property(x => x.Fator).HasColumnType("decimal(18,2)");
            e.Property(x => x.Valor).HasColumnType("decimal(18,2)");
            e.Property(x => x.PremioTotal).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<MetaSeguradora>(e =>
        {
            e.HasIndex(x => new { x.SeguradoraId, x.Mes, x.Ano }).IsUnique();
            e.Property(x => x.MetaPremio).HasColumnType("decimal(18,2)");
            e.HasOne(x => x.Seguradora).WithMany().HasForeignKey(x => x.SeguradoraId);
        });

        modelBuilder.Entity<MetaPremiacao>(e =>
        {
            e.Property(x => x.ValorBonus).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<MetaCrescimento>(e =>
        {
            e.Property(x => x.PercentualMeta).HasColumnType("decimal(10,4)");
            e.Property(x => x.ValorBonus).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<ValorReferencia>(e =>
        {
            e.HasIndex(x => new { x.Colaborador, x.Mes, x.Ano }).IsUnique();
            e.Property(x => x.PremioTotal).HasColumnType("decimal(18,2)");
            e.Property(x => x.ComissaoTotal).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<Cliente>(e =>
        {
            e.HasIndex(x => x.Cpf).IsUnique().HasFilter("\"Cpf\" != ''");
        });

        modelBuilder.Entity<DistribuicaoReferencia>(e =>
        {
            e.Property(x => x.PremioLiquidoRef).HasColumnType("decimal(18,2)");
            e.Property(x => x.ComissaoRef).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<PastaProdutor>(e =>
        {
            e.HasIndex(x => new { x.UsuarioId, x.Caminho }).IsUnique();
            e.HasOne(x => x.Usuario).WithMany().HasForeignKey(x => x.UsuarioId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FavoritoMenu>(e =>
        {
            e.HasIndex(x => new { x.UsuarioId, x.MenuKey }).IsUnique();
            e.HasOne(x => x.Usuario).WithMany().HasForeignKey(x => x.UsuarioId).OnDelete(DeleteBehavior.Cascade);
        });

        ConfigurarNfse(modelBuilder);

        // O app só lida com datas locais (sem fuso horário) — mapeia todas as colunas
        // DateTime para "timestamp without time zone" e normaliza o Kind para Unspecified,
        // já que o Npgsql rejeita DateTime.Now (Kind=Local) em colunas com fuso horário.
        var dateTimeConverter = new ValueConverter<DateTime, DateTime>(
            v => DateTime.SpecifyKind(v, DateTimeKind.Unspecified),
            v => DateTime.SpecifyKind(v, DateTimeKind.Unspecified));

        var nullableDateTimeConverter = new ValueConverter<DateTime?, DateTime?>(
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Unspecified) : v,
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Unspecified) : v);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType == typeof(DateTime))
                {
                    property.SetValueConverter(dateTimeConverter);
                    property.SetColumnType("timestamp without time zone");
                }
                else if (property.ClrType == typeof(DateTime?))
                {
                    property.SetValueConverter(nullableDateTimeConverter);
                    property.SetColumnType("timestamp without time zone");
                }
            }
        }
    }

    private static void ConfigurarNfse(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Seguradora>(e =>
        {
            e.Property(x => x.Cnpj).HasMaxLength(14);
            e.HasIndex(x => x.Cnpj).IsUnique().HasFilter("\"Cnpj\" IS NOT NULL");
        });

        modelBuilder.Entity<EmissorNfse>(e =>
        {
            e.Property(x => x.Cnpj).HasMaxLength(14);
            e.HasIndex(x => x.Cnpj).IsUnique();
            e.Property(x => x.CodigoMunicipioIbge).HasMaxLength(7);
            e.Property(x => x.SerieDps).HasMaxLength(5);
            e.HasOne(x => x.Certificado).WithOne(x => x.Emissor)
                .HasForeignKey<CertificadoEmissor>(x => x.EmissorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CertificadoEmissor>(e =>
        {
            e.HasIndex(x => x.EmissorId).IsUnique();
        });

        modelBuilder.Entity<AliquotaMensal>(e =>
        {
            e.HasIndex(x => new { x.EmissorId, x.Ano, x.Mes }).IsUnique();
            e.Property(x => x.AliquotaIss).HasColumnType("numeric(7,4)");
            e.Property(x => x.AliquotaTributosSimples).HasColumnType("numeric(7,4)");
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ServicoNfse>(e =>
        {
            e.Property(x => x.CodigoTributacaoNacional).HasMaxLength(6);
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Tomador>(e =>
        {
            e.Property(x => x.Documento).HasMaxLength(14);
            e.HasIndex(x => x.Documento).IsUnique();
            e.Ignore(x => x.DocumentoFormatado);
        });

        modelBuilder.Entity<NotaFiscalServico>(e =>
        {
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Servico).WithMany().HasForeignKey(x => x.ServicoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Tomador).WithMany().HasForeignKey(x => x.TomadorId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ChaveAcesso).IsUnique().HasFilter("\"ChaveAcesso\" IS NOT NULL");
            e.HasIndex(x => x.IdDps).IsUnique().HasFilter("\"IdDps\" IS NOT NULL");
            e.HasIndex(x => new { x.Status, x.ProximaTentativaEm });
            e.HasIndex(x => new { x.EmissorId, x.Competencia });
            foreach (var p in new[]
            {
                nameof(NotaFiscalServico.ValorServico), nameof(NotaFiscalServico.DescontoIncondicionado),
                nameof(NotaFiscalServico.ValorIss), nameof(NotaFiscalServico.TributosEstimados),
                nameof(NotaFiscalServico.ValorLiquido),
            })
                e.Property(p).HasColumnType("numeric(18,2)");
            e.Property(x => x.AliquotaIss).HasColumnType("numeric(7,4)");
            e.Property(x => x.AliquotaTributos).HasColumnType("numeric(7,4)");
            e.Property(x => x.ValorRecebido).HasColumnType("numeric(18,2)");
            e.Property(x => x.RecebimentoOrigem).HasMaxLength(20);
            e.Property(x => x.RecebimentoObservacao).HasMaxLength(500);
            e.Property(x => x.RecebimentoPor).HasMaxLength(100);
            e.HasIndex(x => new { x.EmissorId, x.Status, x.RecebidoEm });
        });

        modelBuilder.Entity<ImportacaoOfx>(e =>
        {
            e.HasIndex(x => new { x.EmissorId, x.HashArquivo }).IsUnique();
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.NomeArquivo).HasMaxLength(260);
            e.Property(x => x.HashArquivo).HasMaxLength(64);
            e.Property(x => x.Banco).HasMaxLength(20);
            e.Property(x => x.Conta).HasMaxLength(40);
        });

        modelBuilder.Entity<LancamentoBancario>(e =>
        {
            // O mesmo lançamento pode vir em dois extratos com períodos sobrepostos.
            e.HasIndex(x => new { x.EmissorId, x.Conta, x.FitId }).IsUnique().AreNullsDistinct(false);
            e.HasIndex(x => new { x.EmissorId, x.Situacao, x.Data });
            e.HasIndex(x => x.NotaId);
            e.HasOne(x => x.Importacao).WithMany().HasForeignKey(x => x.ImportacaoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Nota).WithMany().HasForeignKey(x => x.NotaId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Conta).HasMaxLength(40);
            e.Property(x => x.FitId).HasMaxLength(100);
            e.Property(x => x.Valor).HasColumnType("numeric(18,2)");
            e.Property(x => x.Descricao).HasMaxLength(500);
            e.Property(x => x.Documento).HasMaxLength(60);
            e.Property(x => x.ConciliadoPor).HasMaxLength(100);
        });

        modelBuilder.Entity<EventoNfse>(e =>
        {
            e.HasOne(x => x.Nota).WithMany(x => x.Eventos).HasForeignKey(x => x.NotaId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.NotaId, x.Tipo, x.NumeroPedido }).IsUnique();
        });

        modelBuilder.Entity<ImportacaoExtrato>(e =>
        {
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Seguradora).WithMany().HasForeignKey(x => x.SeguradoraId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.EmissorId, x.HashArquivo }).IsUnique();
            e.HasIndex(x => new { x.SeguradoraId, x.NumeroExtrato });
            e.Property(x => x.HashArquivo).HasMaxLength(64);
            e.Property(x => x.TotalImpresso).HasColumnType("numeric(18,2)");
            e.Property(x => x.TotalLido).HasColumnType("numeric(18,2)");
            e.Ignore(x => x.TotalConfere);
        });

        modelBuilder.Entity<ItemExtrato>(e =>
        {
            e.HasOne(x => x.Importacao).WithMany(x => x.Itens).HasForeignKey(x => x.ImportacaoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Nota).WithMany().HasForeignKey(x => x.NotaId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.NotaId);
            e.Property(x => x.Premio).HasColumnType("numeric(18,2)");
            e.Property(x => x.ValorComissao).HasColumnType("numeric(18,2)");
            e.Property(x => x.PercentualComissao).HasColumnType("numeric(7,4)");
        });

        modelBuilder.Entity<AcessoNfse>(e =>
        {
            // Um acesso por usuário e CNPJ; "todos os CNPJs" (EmissorId nulo) também só uma vez.
            e.HasIndex(x => new { x.UsuarioId, x.EmissorId }).IsUnique().AreNullsDistinct(false);
            e.HasOne(x => x.Usuario).WithMany().HasForeignKey(x => x.UsuarioId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Observacao).HasMaxLength(200);
            e.Property(x => x.CriadoPor).HasMaxLength(100);
        });

        modelBuilder.Entity<AuditoriaNfse>(e =>
        {
            e.HasIndex(x => x.Quando);
            e.HasIndex(x => new { x.EmissorId, x.Quando });
            e.HasIndex(x => x.NotaId);
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Nota).WithMany().HasForeignKey(x => x.NotaId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Usuario).HasMaxLength(100);
            e.Property(x => x.Descricao).HasMaxLength(1000);
        });

        modelBuilder.Entity<ChaveApiNfse>(e =>
        {
            e.HasIndex(x => x.Prefixo).IsUnique();
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Nome).HasMaxLength(100);
            e.Property(x => x.Prefixo).HasMaxLength(20);
            e.Ignore(x => x.Ativa);
        });

        modelBuilder.Entity<PedidoApiNfse>(e =>
        {
            // Idempotência: a mesma referência no mesmo CNPJ é o mesmo pedido.
            e.HasIndex(x => new { x.EmissorId, x.Referencia }).IsUnique();
            e.HasIndex(x => x.RecebidoEm);
            e.HasOne(x => x.Chave).WithMany().HasForeignKey(x => x.ChaveId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Nota).WithMany().HasForeignKey(x => x.NotaId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Referencia).HasMaxLength(100);
            e.Property(x => x.HashCorpo).HasMaxLength(64);
            e.Property(x => x.Erro).HasMaxLength(2000);
            e.Property(x => x.TomadorDocumento).HasMaxLength(14);
            e.Property(x => x.TomadorNome).HasMaxLength(300);
            e.Property(x => x.Valor).HasColumnType("numeric(18,2)");
        });

        modelBuilder.Entity<WebhookNfse>(e =>
        {
            e.HasOne(x => x.Emissor).WithMany().HasForeignKey(x => x.EmissorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Nome).HasMaxLength(100);
            e.Property(x => x.Url).HasMaxLength(500);
        });

        modelBuilder.Entity<EntregaWebhookNfse>(e =>
        {
            e.HasIndex(x => new { x.Status, x.ProximaTentativaEm });
            e.HasIndex(x => x.NotaId);
            e.HasIndex(x => x.WebhookId);
            e.HasOne(x => x.Webhook).WithMany().HasForeignKey(x => x.WebhookId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Nota).WithMany().HasForeignKey(x => x.NotaId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Evento).HasMaxLength(50);
            e.Property(x => x.UltimoErro).HasMaxLength(2000);
        });
    }
}
