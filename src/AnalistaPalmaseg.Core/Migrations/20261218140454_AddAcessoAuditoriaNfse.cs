using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AnalistaPalmaseg.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddAcessoAuditoriaNfse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AcessosNfse",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UsuarioId = table.Column<int>(type: "integer", nullable: false),
                    EmissorId = table.Column<int>(type: "integer", nullable: true),
                    Perfil = table.Column<int>(type: "integer", nullable: false),
                    ValidoAte = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Observacao = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CriadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CriadoPor = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcessosNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AcessosNfse_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AcessosNfse_Usuarios_UsuarioId",
                        column: x => x.UsuarioId,
                        principalTable: "Usuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AuditoriasNfse",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Quando = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Usuario = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Acao = table.Column<int>(type: "integer", nullable: false),
                    Descricao = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    EmissorId = table.Column<int>(type: "integer", nullable: true),
                    NotaId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditoriasNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditoriasNfse_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_AuditoriasNfse_NotasFiscaisServico_NotaId",
                        column: x => x.NotaId,
                        principalTable: "NotasFiscaisServico",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AcessosNfse_EmissorId",
                table: "AcessosNfse",
                column: "EmissorId");

            migrationBuilder.CreateIndex(
                name: "IX_AcessosNfse_UsuarioId_EmissorId",
                table: "AcessosNfse",
                columns: new[] { "UsuarioId", "EmissorId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriasNfse_EmissorId_Quando",
                table: "AuditoriasNfse",
                columns: new[] { "EmissorId", "Quando" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriasNfse_NotaId",
                table: "AuditoriasNfse",
                column: "NotaId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriasNfse_Quando",
                table: "AuditoriasNfse",
                column: "Quando");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AcessosNfse");

            migrationBuilder.DropTable(
                name: "AuditoriasNfse");
        }
    }
}
