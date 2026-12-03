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
            migrationBuilder.Sql("""
                ALTER TABLE customers DISABLE ROW LEVEL SECURITY;
                UPDATE customers SET document = NULLIF(upper(regexp_replace(document, '[^a-zA-Z0-9]', '', 'g')), '') WHERE document IS NOT NULL;
                ALTER TABLE customers ENABLE ROW LEVEL SECURITY;
                ALTER TABLE customers FORCE ROW LEVEL SECURITY;
                """);
            migrationBuilder.AddColumn<DateOnly>(
                name: "competence",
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
                    default_price_cents = table.Column<long>(type: "bigint", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false)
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
                    price_cents = table.Column<long>(type: "bigint", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    first_due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    reference_day = table.Column<int>(type: "integer", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true)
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
                name: "IX_charges_tenant_id_subscription_id_competence",
                table: "charges",
                columns: new[] { "tenant_id", "subscription_id", "competence" },
                unique: true,
                filter: "subscription_id IS NOT NULL AND competence IS NOT NULL");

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
                CREATE POLICY tenant_isolation ON products USING (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid) WITH CHECK (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid);
                ALTER TABLE subscriptions ENABLE ROW LEVEL SECURITY;
                ALTER TABLE subscriptions FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON subscriptions USING (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid) WITH CHECK (tenant_id = nullif(current_setting('easycob.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_charges_subscriptions_tenant_id_subscription_id",
                table: "charges");

            migrationBuilder.DropTable(
                name: "subscriptions");

            migrationBuilder.DropTable(
                name: "products");

            migrationBuilder.DropIndex(
                name: "IX_charges_tenant_id_subscription_id_competence",
                table: "charges");

            migrationBuilder.DropColumn(
                name: "competence",
                table: "charges");

            migrationBuilder.DropColumn(
                name: "subscription_id",
                table: "charges");
        }
    }
}
