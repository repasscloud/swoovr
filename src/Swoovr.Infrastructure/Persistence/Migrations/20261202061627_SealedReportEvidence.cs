using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SealedReportEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "hold_id",
                table: "evidence_items",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "case_id",
                table: "evidence_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "report_id",
                table: "evidence_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "snapshot",
                table: "case_evidence",
                type: "character varying(8192)",
                maxLength: 8192,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(8192)",
                oldMaxLength: 8192);

            migrationBuilder.AddColumn<Guid>(
                name: "evidence_item_id",
                table: "case_evidence",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "sha256",
                table: "case_evidence",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_evidence_items_case_id",
                table: "evidence_items",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_evidence_items_report_id",
                table: "evidence_items",
                column: "report_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_evidence_items_owner",
                table: "evidence_items",
                sql: "hold_id IS NOT NULL OR (case_id IS NOT NULL AND report_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_case_evidence_evidence_item_id",
                table: "case_evidence",
                column: "evidence_item_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_case_evidence_content",
                table: "case_evidence",
                sql: "snapshot IS NOT NULL OR evidence_item_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_case_evidence_evidence_items_evidence_item_id",
                table: "case_evidence",
                column: "evidence_item_id",
                principalTable: "evidence_items",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_evidence_items_moderation_cases_case_id",
                table: "evidence_items",
                column: "case_id",
                principalTable: "moderation_cases",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_evidence_items_reports_report_id",
                table: "evidence_items",
                column: "report_id",
                principalTable: "reports",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_case_evidence_evidence_items_evidence_item_id",
                table: "case_evidence");

            migrationBuilder.DropForeignKey(
                name: "fk_evidence_items_moderation_cases_case_id",
                table: "evidence_items");

            migrationBuilder.DropForeignKey(
                name: "fk_evidence_items_reports_report_id",
                table: "evidence_items");

            migrationBuilder.DropIndex(
                name: "ix_evidence_items_case_id",
                table: "evidence_items");

            migrationBuilder.DropIndex(
                name: "ix_evidence_items_report_id",
                table: "evidence_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_evidence_items_owner",
                table: "evidence_items");

            migrationBuilder.DropIndex(
                name: "ix_case_evidence_evidence_item_id",
                table: "case_evidence");

            migrationBuilder.DropCheckConstraint(
                name: "ck_case_evidence_content",
                table: "case_evidence");

            migrationBuilder.DropColumn(
                name: "case_id",
                table: "evidence_items");

            migrationBuilder.DropColumn(
                name: "report_id",
                table: "evidence_items");

            migrationBuilder.DropColumn(
                name: "evidence_item_id",
                table: "case_evidence");

            migrationBuilder.DropColumn(
                name: "sha256",
                table: "case_evidence");

            migrationBuilder.AlterColumn<Guid>(
                name: "hold_id",
                table: "evidence_items",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "snapshot",
                table: "case_evidence",
                type: "character varying(8192)",
                maxLength: 8192,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(8192)",
                oldMaxLength: 8192,
                oldNullable: true);
        }
    }
}
