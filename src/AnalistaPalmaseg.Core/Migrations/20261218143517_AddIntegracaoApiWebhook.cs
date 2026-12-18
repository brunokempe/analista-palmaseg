using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AnalistaPalmaseg.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddIntegracaoApiWebhook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ChavesApiNfse",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    Nome = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Prefixo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    HashSegredo = table.Column<byte[]>(type: "bytea", nullable: false),
                    PermiteCancelar = table.Column<bool>(type: "boolean", nullable: false),
                    CriadaEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CriadaPor = table.Column<string>(type: "text", nullable: true),
                    UltimoUsoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RevogadaEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RevogadaPor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChavesApiNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChavesApiNfse_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WebhooksNfse",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: true),
                    Nome = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    SegredoCifrado = table.Column<byte[]>(type: "bytea", nullable: false),
                    Eventos = table.Column<int>(type: "integer", nullable: false),
                    Ativo = table.Column<bool>(type: "boolean", nullable: false),
                    CriadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CriadoPor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebhooksNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WebhooksNfse_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PedidosApiNfse",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ChaveId = table.Column<int>(type: "integer", nullable: false),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    Referencia = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    HashCorpo = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Corpo = table.Column<string>(type: "text", nullable: false),
                    RecebidoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Situacao = table.Column<int>(type: "integer", nullable: false),
                    Erro = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    NotaId = table.Column<int>(type: "integer", nullable: true),
                    TomadorDocumento = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    TomadorNome = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Valor = table.Column<decimal>(type: "numeric(18,2)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PedidosApiNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PedidosApiNfse_ChavesApiNfse_ChaveId",
                        column: x => x.ChaveId,
                        principalTable: "ChavesApiNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PedidosApiNfse_NotasFiscaisServico_NotaId",
                        column: x => x.NotaId,
                        principalTable: "NotasFiscaisServico",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "EntregasWebhookNfse",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WebhookId = table.Column<int>(type: "integer", nullable: false),
                    NotaId = table.Column<int>(type: "integer", nullable: true),
                    Evento = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    EventoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Corpo = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    CriadaEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ProximaTentativaEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    EnviandoDesde = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    EntregueEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    UltimoStatusHttp = table.Column<int>(type: "integer", nullable: true),
                    UltimoErro = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EntregasWebhookNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EntregasWebhookNfse_NotasFiscaisServico_NotaId",
                        column: x => x.NotaId,
                        principalTable: "NotasFiscaisServico",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_EntregasWebhookNfse_WebhooksNfse_WebhookId",
                        column: x => x.WebhookId,
                        principalTable: "WebhooksNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChavesApiNfse_EmissorId",
                table: "ChavesApiNfse",
                column: "EmissorId");

            migrationBuilder.CreateIndex(
                name: "IX_ChavesApiNfse_Prefixo",
                table: "ChavesApiNfse",
                column: "Prefixo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EntregasWebhookNfse_NotaId",
                table: "EntregasWebhookNfse",
                column: "NotaId");

            migrationBuilder.CreateIndex(
                name: "IX_EntregasWebhookNfse_Status_ProximaTentativaEm",
                table: "EntregasWebhookNfse",
                columns: new[] { "Status", "ProximaTentativaEm" });

            migrationBuilder.CreateIndex(
                name: "IX_EntregasWebhookNfse_WebhookId",
                table: "EntregasWebhookNfse",
                column: "WebhookId");

            migrationBuilder.CreateIndex(
                name: "IX_PedidosApiNfse_ChaveId",
                table: "PedidosApiNfse",
                column: "ChaveId");

            migrationBuilder.CreateIndex(
                name: "IX_PedidosApiNfse_EmissorId_Referencia",
                table: "PedidosApiNfse",
                columns: new[] { "EmissorId", "Referencia" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PedidosApiNfse_NotaId",
                table: "PedidosApiNfse",
                column: "NotaId");

            migrationBuilder.CreateIndex(
                name: "IX_PedidosApiNfse_RecebidoEm",
                table: "PedidosApiNfse",
                column: "RecebidoEm");

            migrationBuilder.CreateIndex(
                name: "IX_WebhooksNfse_EmissorId",
                table: "WebhooksNfse",
                column: "EmissorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EntregasWebhookNfse");

            migrationBuilder.DropTable(
                name: "PedidosApiNfse");

            migrationBuilder.DropTable(
                name: "WebhooksNfse");

            migrationBuilder.DropTable(
                name: "ChavesApiNfse");
        }
    }
}
