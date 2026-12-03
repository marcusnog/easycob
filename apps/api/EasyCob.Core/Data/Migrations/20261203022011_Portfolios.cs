using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyCob.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Portfolios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "portfolio_id",
                table: "customers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_users_tenant_id_id",
                table: "users",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateTable(
                name: "portfolios",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    normalized_name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    responsible_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_portfolios", x => x.id);
                    table.UniqueConstraint("AK_portfolios_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_portfolios_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_portfolios_users_tenant_id_responsible_user_id",
                        columns: x => new { x.tenant_id, x.responsible_user_id },
                        principalTable: "users",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_customers_tenant_id_portfolio_id",
                table: "customers",
                columns: new[] { "tenant_id", "portfolio_id" });

            migrationBuilder.CreateIndex(
                name: "IX_portfolios_tenant_id_normalized_name",
                table: "portfolios",
                columns: new[] { "tenant_id", "normalized_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_portfolios_tenant_id_responsible_user_id",
                table: "portfolios",
                columns: new[] { "tenant_id", "responsible_user_id" });

            migrationBuilder.AddForeignKey(
                name: "FK_customers_portfolios_tenant_id_portfolio_id",
                table: "customers",
                columns: new[] { "tenant_id", "portfolio_id" },
                principalTable: "portfolios",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                ALTER TABLE portfolios ENABLE ROW LEVEL SECURITY;
                ALTER TABLE portfolios FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON portfolios USING (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid) WITH CHECK (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_customers_portfolios_tenant_id_portfolio_id",
                table: "customers");

            migrationBuilder.DropTable(
                name: "portfolios");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_users_tenant_id_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "IX_customers_tenant_id_portfolio_id",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "portfolio_id",
                table: "customers");
        }
    }
}
