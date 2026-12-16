using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Orofoods.Web.Data.MigrationsPostgreSql
{
    /// <inheritdoc />
    public partial class AddMercadoPagoPointReceivables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MercadoPagoPointReceivables",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PaymentId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    MercadoPagoOrderId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OrofoodsOrderId = table.Column<int>(type: "integer", nullable: true),
                    OrofoodsPaymentAttemptId = table.Column<int>(type: "integer", nullable: true),
                    ExternalReference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    OperationType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    StatusDetail = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    PaymentType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    TerminalId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    PosId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    StoreId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    DateCreated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DateApproved = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DateLastUpdated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PaymentDateUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    GrossAmount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    FeeAmount = table.Column<decimal?>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    NetAmount = table.Column<decimal?>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    RefundedAmount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    Origin = table.Column<string>(type: "text", nullable: false),
                    AssociationResult = table.Column<string>(type: "text", nullable: false),
                    SuggestedInvoiceId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    RomaneioNumber = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    LastSynchronizedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MercadoPagoPointReceivables", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MercadoPagoPointReceivablesSyncStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LastSuccessfulSyncAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastUpdatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MercadoPagoPointReceivablesSyncStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MercadoPagoPointReceivables_PaymentDateUtcTicks_PaymentId",
                table: "MercadoPagoPointReceivables",
                columns: new[] { "PaymentDateUtcTicks", "PaymentId" });

            migrationBuilder.CreateIndex(
                name: "IX_MercadoPagoPointReceivables_PaymentId",
                table: "MercadoPagoPointReceivables",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MercadoPagoPointReceivables_PosId",
                table: "MercadoPagoPointReceivables",
                column: "PosId");

            migrationBuilder.CreateIndex(
                name: "IX_MercadoPagoPointReceivables_Status_PaymentDateUtcTicks",
                table: "MercadoPagoPointReceivables",
                columns: new[] { "Status", "PaymentDateUtcTicks" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MercadoPagoPointReceivables");

            migrationBuilder.DropTable(
                name: "MercadoPagoPointReceivablesSyncStates");
        }
    }
}
