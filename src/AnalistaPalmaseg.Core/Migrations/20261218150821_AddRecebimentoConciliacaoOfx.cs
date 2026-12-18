using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AnalistaPalmaseg.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddRecebimentoConciliacaoOfx : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "RecebidoEm",
                table: "NotasFiscaisServico",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecebimentoObservacao",
                table: "NotasFiscaisServico",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecebimentoOrigem",
                table: "NotasFiscaisServico",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecebimentoPor",
                table: "NotasFiscaisServico",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ValorRecebido",
                table: "NotasFiscaisServico",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ImportacoesOfx",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    NomeArquivo = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    HashArquivo = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Banco = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Conta = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    PeriodoDe = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PeriodoAte = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    QtdeLancamentos = table.Column<int>(type: "integer", nullable: false),
                    QtdeNovos = table.Column<int>(type: "integer", nullable: false),
                    QtdeConciliados = table.Column<int>(type: "integer", nullable: false),
                    ImportadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ImportadoPor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportacoesOfx", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportacoesOfx_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LancamentosBancarios",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ImportacaoId = table.Column<int>(type: "integer", nullable: false),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    Conta = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    FitId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Data = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Valor = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Descricao = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Documento = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Situacao = table.Column<int>(type: "integer", nullable: false),
                    NotaId = table.Column<int>(type: "integer", nullable: true),
                    ConciliadoPor = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ConciliadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LancamentosBancarios", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LancamentosBancarios_ImportacoesOfx_ImportacaoId",
                        column: x => x.ImportacaoId,
                        principalTable: "ImportacoesOfx",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LancamentosBancarios_NotasFiscaisServico_NotaId",
                        column: x => x.NotaId,
                        principalTable: "NotasFiscaisServico",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NotasFiscaisServico_EmissorId_Status_RecebidoEm",
                table: "NotasFiscaisServico",
                columns: new[] { "EmissorId", "Status", "RecebidoEm" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportacoesOfx_EmissorId_HashArquivo",
                table: "ImportacoesOfx",
                columns: new[] { "EmissorId", "HashArquivo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LancamentosBancarios_EmissorId_Conta_FitId",
                table: "LancamentosBancarios",
                columns: new[] { "EmissorId", "Conta", "FitId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_LancamentosBancarios_EmissorId_Situacao_Data",
                table: "LancamentosBancarios",
                columns: new[] { "EmissorId", "Situacao", "Data" });

            migrationBuilder.CreateIndex(
                name: "IX_LancamentosBancarios_ImportacaoId",
                table: "LancamentosBancarios",
                column: "ImportacaoId");

            migrationBuilder.CreateIndex(
                name: "IX_LancamentosBancarios_NotaId",
                table: "LancamentosBancarios",
                column: "NotaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LancamentosBancarios");

            migrationBuilder.DropTable(
                name: "ImportacoesOfx");

            migrationBuilder.DropIndex(
                name: "IX_NotasFiscaisServico_EmissorId_Status_RecebidoEm",
                table: "NotasFiscaisServico");

            migrationBuilder.DropColumn(
                name: "RecebidoEm",
                table: "NotasFiscaisServico");

            migrationBuilder.DropColumn(
                name: "RecebimentoObservacao",
                table: "NotasFiscaisServico");

            migrationBuilder.DropColumn(
                name: "RecebimentoOrigem",
                table: "NotasFiscaisServico");

            migrationBuilder.DropColumn(
                name: "RecebimentoPor",
                table: "NotasFiscaisServico");

            migrationBuilder.DropColumn(
                name: "ValorRecebido",
                table: "NotasFiscaisServico");
        }
    }
}
