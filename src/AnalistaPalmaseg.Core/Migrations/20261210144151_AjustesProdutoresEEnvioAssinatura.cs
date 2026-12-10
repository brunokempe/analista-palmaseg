using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalistaPalmaseg.Core.Migrations
{
    /// <inheritdoc />
    public partial class AjustesProdutoresEEnvioAssinatura : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EnviadoAssinatura",
                table: "SeguroNovos",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EnviadoAssinatura",
                table: "RelatorioRenovacoes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Produtor digitado sem acento ("Marcio") duplicava o "Márcio" nas listas de produtores:
            // unifica os registros no nome correto.
            migrationBuilder.Sql("UPDATE \"RelatorioRenovacoes\" SET \"NovoProdutor\" = 'Márcio' WHERE TRIM(\"NovoProdutor\") = 'Marcio';");
            migrationBuilder.Sql("UPDATE \"SeguroNovos\" SET \"CriadoPor\" = 'Márcio' WHERE TRIM(\"CriadoPor\") = 'Marcio';");
            migrationBuilder.Sql("UPDATE \"Leads\" SET \"Produtor\" = 'Márcio' WHERE TRIM(\"Produtor\") = 'Marcio';");

            // "Cancelado/Recusado" (digitado à mão) passa a ser só "Recusado", separado de "Cancelado".
            migrationBuilder.Sql("UPDATE \"RelatorioRenovacoes\" SET \"NovoProdutor\" = 'Recusado' WHERE TRIM(\"NovoProdutor\") = 'Cancelado/Recusado';");
            migrationBuilder.Sql("UPDATE \"RelatorioRenovacoes\" SET \"SituacaoAcompanhamento\" = 'Recusado' WHERE TRIM(\"SituacaoAcompanhamento\") = 'Cancelado/Recusado';");
            migrationBuilder.Sql("UPDATE \"SeguroNovos\" SET \"StatusSeguro\" = 'Recusado' WHERE TRIM(\"StatusSeguro\") = 'Cancelado/Recusado';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EnviadoAssinatura",
                table: "SeguroNovos");

            migrationBuilder.DropColumn(
                name: "EnviadoAssinatura",
                table: "RelatorioRenovacoes");
        }
    }
}
