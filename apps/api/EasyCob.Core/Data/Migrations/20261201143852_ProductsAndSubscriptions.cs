using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyCob.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProductsAndSubscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "period_date",
                table: "charges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "subscription_id",
                table: "charges",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "products",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_products", x => x.id);
                    table.UniqueConstraint("AK_products_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_products_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    day_of_month = table.Column<int>(type: "integer", nullable: false),
                    next_due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscriptions", x => x.id);
                    table.UniqueConstraint("AK_subscriptions_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_subscriptions_customers_tenant_id_customer_id",
                        columns: x => new { x.tenant_id, x.customer_id },
                        principalTable: "customers",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subscriptions_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_subscriptions_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_charges_tenant_id_subscription_id_period_date",
                table: "charges",
                columns: new[] { "tenant_id", "subscription_id", "period_date" },
                unique: true,
                filter: "subscription_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_products_tenant_id_name",
                table: "products",
                columns: new[] { "tenant_id", "name" });

            migrationBuilder.CreateIndex(
                name: "IX_subscriptions_tenant_id_customer_id",
                table: "subscriptions",
                columns: new[] { "tenant_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "IX_subscriptions_tenant_id_product_id",
                table: "subscriptions",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "IX_subscriptions_tenant_id_status_next_due_date",
                table: "subscriptions",
                columns: new[] { "tenant_id", "status", "next_due_date" });

            migrationBuilder.AddForeignKey(
                name: "FK_charges_subscriptions_tenant_id_subscription_id",
                table: "charges",
                columns: new[] { "tenant_id", "subscription_id" },
                principalTable: "subscriptions",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                ALTER TABLE products ENABLE ROW LEVEL SECURITY;
                ALTER TABLE products FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON products
                    USING (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid)
                    WITH CHECK (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid);
                """);

            migrationBuilder.Sql("""
                ALTER TABLE subscriptions ENABLE ROW LEVEL SECURITY;
                ALTER TABLE subscriptions FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON subscriptions
                    USING (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid)
                    WITH CHECK (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_charges_subscriptions_tenant_id_subscription_id",
                table: "charges");

            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS tenant_isolation ON subscriptions;
                ALTER TABLE subscriptions NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE subscriptions DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "subscriptions");

            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS tenant_isolation ON products;
                ALTER TABLE products NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE products DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "products");

            migrationBuilder.DropIndex(
                name: "IX_charges_tenant_id_subscription_id_period_date",
                table: "charges");

            migrationBuilder.DropColumn(
                name: "period_date",
                table: "charges");

            migrationBuilder.DropColumn(
                name: "subscription_id",
                table: "charges");
        }
    }
}
