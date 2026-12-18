using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace AnalistaPalmaseg.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddEmissorNfse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Cnpj",
                table: "Seguradoras",
                type: "character varying(14)",
                maxLength: 14,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EmissoresNfse",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    RazaoSocial = table.Column<string>(type: "text", nullable: false),
                    NomeFantasia = table.Column<string>(type: "text", nullable: true),
                    InscricaoMunicipal = table.Column<string>(type: "text", nullable: true),
                    CodigoMunicipioIbge = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Municipio = table.Column<string>(type: "text", nullable: true),
                    Uf = table.Column<string>(type: "text", nullable: true),
                    Cep = table.Column<string>(type: "text", nullable: true),
                    Logradouro = table.Column<string>(type: "text", nullable: true),
                    Numero = table.Column<string>(type: "text", nullable: true),
                    Complemento = table.Column<string>(type: "text", nullable: true),
                    Bairro = table.Column<string>(type: "text", nullable: true),
                    Telefone = table.Column<string>(type: "text", nullable: true),
                    Email = table.Column<string>(type: "text", nullable: true),
                    OpcaoSimplesNacional = table.Column<int>(type: "integer", nullable: false),
                    RegimeEspecialTributacao = table.Column<int>(type: "integer", nullable: false),
                    Ambiente = table.Column<int>(type: "integer", nullable: false),
                    SerieDps = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    ProximoNumeroDps = table.Column<long>(type: "bigint", nullable: false),
                    Ativo = table.Column<bool>(type: "boolean", nullable: false),
                    CriadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmissoresNfse", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Tomadores",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TipoPessoa = table.Column<int>(type: "integer", nullable: false),
                    Documento = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    Nome = table.Column<string>(type: "text", nullable: false),
                    Email = table.Column<string>(type: "text", nullable: true),
                    Telefone = table.Column<string>(type: "text", nullable: true),
                    Cep = table.Column<string>(type: "text", nullable: true),
                    Logradouro = table.Column<string>(type: "text", nullable: true),
                    Numero = table.Column<string>(type: "text", nullable: true),
                    Complemento = table.Column<string>(type: "text", nullable: true),
                    Bairro = table.Column<string>(type: "text", nullable: true),
                    CodigoMunicipioIbge = table.Column<string>(type: "text", nullable: true),
                    Municipio = table.Column<string>(type: "text", nullable: true),
                    Uf = table.Column<string>(type: "text", nullable: true),
                    ClienteId = table.Column<int>(type: "integer", nullable: true),
                    SeguradoraId = table.Column<int>(type: "integer", nullable: true),
                    Origem = table.Column<int>(type: "integer", nullable: false),
                    CriadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tomadores", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AliquotasMensais",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    Ano = table.Column<int>(type: "integer", nullable: false),
                    Mes = table.Column<int>(type: "integer", nullable: false),
                    AliquotaIss = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                    AliquotaTributosSimples = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                    InformadaEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    InformadaPor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AliquotasMensais", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AliquotasMensais_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CertificadosEmissor",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    PfxCifrado = table.Column<byte[]>(type: "bytea", nullable: false),
                    SenhaCifrada = table.Column<byte[]>(type: "bytea", nullable: false),
                    Titular = table.Column<string>(type: "text", nullable: false),
                    CnpjCertificado = table.Column<string>(type: "text", nullable: true),
                    Thumbprint = table.Column<string>(type: "text", nullable: false),
                    ValidoDe = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ValidoAte = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CarregadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CarregadoPor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CertificadosEmissor", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CertificadosEmissor_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ServicosNfse",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    Nome = table.Column<string>(type: "text", nullable: false),
                    CodigoTributacaoNacional = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    CodigoTributacaoMunicipal = table.Column<string>(type: "text", nullable: true),
                    CodigoNbs = table.Column<string>(type: "text", nullable: true),
                    DescricaoPadrao = table.Column<string>(type: "text", nullable: false),
                    IssRetidoPadrao = table.Column<bool>(type: "boolean", nullable: false),
                    Ativo = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServicosNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ServicosNfse_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NotasFiscaisServico",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EmissorId = table.Column<int>(type: "integer", nullable: false),
                    ServicoId = table.Column<int>(type: "integer", nullable: false),
                    TomadorId = table.Column<int>(type: "integer", nullable: false),
                    SerieDps = table.Column<string>(type: "text", nullable: false),
                    NumeroDps = table.Column<long>(type: "bigint", nullable: true),
                    IdDps = table.Column<string>(type: "text", nullable: true),
                    Ambiente = table.Column<int>(type: "integer", nullable: false),
                    Competencia = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    DataEmissao = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ValorServico = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    DescontoIncondicionado = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    AliquotaIss = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                    ValorIss = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    IssRetido = table.Column<bool>(type: "boolean", nullable: false),
                    AliquotaTributos = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                    TributosEstimados = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    ValorLiquido = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Descricao = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ChaveAcesso = table.Column<string>(type: "text", nullable: true),
                    NumeroNfse = table.Column<string>(type: "text", nullable: true),
                    DataAutorizacao = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    XmlDps = table.Column<string>(type: "text", nullable: true),
                    XmlNfse = table.Column<string>(type: "text", nullable: true),
                    DanfsePdf = table.Column<byte[]>(type: "bytea", nullable: true),
                    CodigoRejeicao = table.Column<string>(type: "text", nullable: true),
                    MensagemRejeicao = table.Column<string>(type: "text", nullable: true),
                    Alertas = table.Column<string>(type: "text", nullable: true),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    ProximaTentativaEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    TransmitindoDesde = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    NotaSubstituidaId = table.Column<int>(type: "integer", nullable: true),
                    CodigoMotivoSubstituicao = table.Column<string>(type: "text", nullable: true),
                    MotivoSubstituicao = table.Column<string>(type: "text", nullable: true),
                    ReferenciaExterna = table.Column<string>(type: "text", nullable: true),
                    EmitidaPor = table.Column<string>(type: "text", nullable: true),
                    CriadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotasFiscaisServico", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotasFiscaisServico_EmissoresNfse_EmissorId",
                        column: x => x.EmissorId,
                        principalTable: "EmissoresNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NotasFiscaisServico_ServicosNfse_ServicoId",
                        column: x => x.ServicoId,
                        principalTable: "ServicosNfse",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NotasFiscaisServico_Tomadores_TomadorId",
                        column: x => x.TomadorId,
                        principalTable: "Tomadores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EventosNfse",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NotaId = table.Column<int>(type: "integer", nullable: false),
                    Tipo = table.Column<int>(type: "integer", nullable: false),
                    NumeroPedido = table.Column<int>(type: "integer", nullable: false),
                    CodigoMotivo = table.Column<string>(type: "text", nullable: false),
                    Motivo = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    XmlPedido = table.Column<string>(type: "text", nullable: true),
                    XmlRetorno = table.Column<string>(type: "text", nullable: true),
                    CodigoErro = table.Column<string>(type: "text", nullable: true),
                    MensagemErro = table.Column<string>(type: "text", nullable: true),
                    CriadoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    RegistradoEm = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SolicitadoPor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EventosNfse", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EventosNfse_NotasFiscaisServico_NotaId",
                        column: x => x.NotaId,
                        principalTable: "NotasFiscaisServico",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Seguradoras_Cnpj",
                table: "Seguradoras",
                column: "Cnpj",
                unique: true,
                filter: "\"Cnpj\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AliquotasMensais_EmissorId_Ano_Mes",
                table: "AliquotasMensais",
                columns: new[] { "EmissorId", "Ano", "Mes" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CertificadosEmissor_EmissorId",
                table: "CertificadosEmissor",
                column: "EmissorId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmissoresNfse_Cnpj",
                table: "EmissoresNfse",
                column: "Cnpj",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EventosNfse_NotaId_Tipo_NumeroPedido",
                table: "EventosNfse",
                columns: new[] { "NotaId", "Tipo", "NumeroPedido" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotasFiscaisServico_ChaveAcesso",
                table: "NotasFiscaisServico",
                column: "ChaveAcesso",
                unique: true,
                filter: "\"ChaveAcesso\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NotasFiscaisServico_EmissorId_Competencia",
                table: "NotasFiscaisServico",
                columns: new[] { "EmissorId", "Competencia" });

            migrationBuilder.CreateIndex(
                name: "IX_NotasFiscaisServico_IdDps",
                table: "NotasFiscaisServico",
                column: "IdDps",
                unique: true,
                filter: "\"IdDps\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NotasFiscaisServico_ServicoId",
                table: "NotasFiscaisServico",
                column: "ServicoId");

            migrationBuilder.CreateIndex(
                name: "IX_NotasFiscaisServico_Status_ProximaTentativaEm",
                table: "NotasFiscaisServico",
                columns: new[] { "Status", "ProximaTentativaEm" });

            migrationBuilder.CreateIndex(
                name: "IX_NotasFiscaisServico_TomadorId",
                table: "NotasFiscaisServico",
                column: "TomadorId");

            migrationBuilder.CreateIndex(
                name: "IX_ServicosNfse_EmissorId",
                table: "ServicosNfse",
                column: "EmissorId");

            migrationBuilder.CreateIndex(
                name: "IX_Tomadores_Documento",
                table: "Tomadores",
                column: "Documento",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AliquotasMensais");

            migrationBuilder.DropTable(
                name: "CertificadosEmissor");

            migrationBuilder.DropTable(
                name: "EventosNfse");

            migrationBuilder.DropTable(
                name: "NotasFiscaisServico");

            migrationBuilder.DropTable(
                name: "ServicosNfse");

            migrationBuilder.DropTable(
                name: "Tomadores");

            migrationBuilder.DropTable(
                name: "EmissoresNfse");

            migrationBuilder.DropIndex(
                name: "IX_Seguradoras_Cnpj",
                table: "Seguradoras");

            migrationBuilder.DropColumn(
                name: "Cnpj",
                table: "Seguradoras");
        }
    }
}
