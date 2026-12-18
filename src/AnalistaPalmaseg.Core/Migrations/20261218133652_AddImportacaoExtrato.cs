using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AnalistaPalmaseg.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddImportacaoExtrato : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ImportacoesExtrato",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    SeguradoraId = table.Column<int>(type: "integer", nullable: true),
                    SeguradoraLida = table.Column<string>(type: "text", nullable: true),
                    CnpjSeguradoraLido = table.Column<string>(type: "text", nullable: true),
                    NumeroExtrato = table.Column<string>(type: "text", nullable: true),
                    DataExtrato = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PeriodoDe = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PeriodoAte = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    NomeArquivo = table.Column<string>(type: "text", nullable: false),
                    HashArquivo = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArquivoPdf = table.Column<byte[]>(type: "bytea", nullable: true),
                    TotalImpresso = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    TotalLido = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Competencia = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Modo = table.Column<int>(type: "integer", nullable: false),
                    Rodape = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ModeloIa = table.Column<string>(type: "text", nullable: true),
                    TokensEntrada = table.Column<int>(type: "integer", nullable: false),
                    TokensSaida = table.Column<int>(type: "integer", nullable: false),
                    AvisosLeitura = table.Column<string>(type: "text", nullable: true),
                    CriadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CriadoPor = table.Column<string>(type: "text", nullable: true),
                    EmitidaEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    EmitidaPor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportacoesExtrato", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportacoesExtrato_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportacoesExtrato_Seguradoras_SeguradoraId",
                        column: x => x.SeguradoraId,
                        principalTable: "Seguradoras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ItensExtrato",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ImportacaoId = table.Column<int>(type: "integer", nullable: false),
                    Ordem = table.Column<int>(type: "integer", nullable: false),
                    Segurado = table.Column<string>(type: "text", nullable: false),
                    DocumentoSegurado = table.Column<string>(type: "text", nullable: true),
                    NumeroApolice = table.Column<string>(type: "text", nullable: true),
                    Endosso = table.Column<string>(type: "text", nullable: true),
                    Proposta = table.Column<string>(type: "text", nullable: true),
                    Parcela = table.Column<string>(type: "text", nullable: true),
                    Ramo = table.Column<string>(type: "text", nullable: true),
                    Premio = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    PercentualComissao = table.Column<decimal>(type: "numeric(7,4)", nullable: true),
                    ValorComissao = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Selecionado = table.Column<bool>(type: "boolean", nullable: false),
                    ApoliceId = table.Column<int>(type: "integer", nullable: true),
                    SeguroNovoId = table.Column<int>(type: "integer", nullable: true),
                    Vinculo = table.Column<string>(type: "text", nullable: true),
                    NotaId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItensExtrato", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ItensExtrato_ImportacoesExtrato_ImportacaoId",
                        column: x => x.ImportacaoId,
                        principalTable: "ImportacoesExtrato",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ItensExtrato_NotasFiscaisServico_NotaId",
                        column: x => x.NotaId,
                        principalTable: "NotasFiscaisServico",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ImportacoesExtrato_EmissorId_HashArquivo",
                table: "ImportacoesExtrato",
                columns: new[] { "EmissorId", "HashArquivo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ImportacoesExtrato_SeguradoraId_NumeroExtrato",
                table: "ImportacoesExtrato",
                columns: new[] { "SeguradoraId", "NumeroExtrato" });

            migrationBuilder.CreateIndex(
                name: "IX_ItensExtrato_ImportacaoId",
                table: "ItensExtrato",
                column: "ImportacaoId");

            migrationBuilder.CreateIndex(
                name: "IX_ItensExtrato_NotaId",
                table: "ItensExtrato",
                column: "NotaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ItensExtrato");

            migrationBuilder.DropTable(
                name: "ImportacoesExtrato");
        }
    }
}
