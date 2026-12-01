using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyCob.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class TemplateParametersAndMessageOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cancel_reason",
                table: "messages",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "collection_rule_id",
                table: "messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                table: "messages",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "installment_id",
                table: "messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "origin",
                table: "messages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<List<string>>(
                name: "rendered_parameters",
                table: "messages",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "body_preview",
                table: "message_templates",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "parameters",
                table: "message_templates",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_installments_tenant_id_id",
                table: "installments",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_messages_tenant_id_idempotency_key",
                table: "messages",
                columns: new[] { "tenant_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_messages_tenant_id_installment_id_collection_rule_id",
                table: "messages",
                columns: new[] { "tenant_id", "installment_id", "collection_rule_id" },
                unique: true,
                filter: "collection_rule_id IS NOT NULL AND installment_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_messages_installments_tenant_id_installment_id",
                table: "messages",
                columns: new[] { "tenant_id", "installment_id" },
                principalTable: "installments",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_messages_installments_tenant_id_installment_id",
                table: "messages");

            migrationBuilder.DropIndex(
                name: "IX_messages_tenant_id_idempotency_key",
                table: "messages");

            migrationBuilder.DropIndex(
                name: "IX_messages_tenant_id_installment_id_collection_rule_id",
                table: "messages");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_installments_tenant_id_id",
                table: "installments");

            migrationBuilder.DropColumn(
                name: "cancel_reason",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "collection_rule_id",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "installment_id",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "origin",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "rendered_parameters",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "body_preview",
                table: "message_templates");

            migrationBuilder.DropColumn(
                name: "parameters",
                table: "message_templates");
        }
    }
}
