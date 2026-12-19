using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261219145741_DeliveryAndApproval : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "FormApprovalRequired",
            table: "_settings",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "DecidedAt",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DecidedBy",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Decision",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "FormId",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PublishedRevision",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReceiptId",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "_form_approvals",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                FormId = table.Column<string>(type: "TEXT", nullable: false),
                EditRevision = table.Column<string>(type: "TEXT", nullable: false),
                Digest = table.Column<string>(type: "TEXT", nullable: false),
                AuthorId = table.Column<string>(type: "TEXT", nullable: true),
                RequestedBy = table.Column<string>(type: "TEXT", nullable: false),
                RequestedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                Status = table.Column<string>(type: "TEXT", nullable: false),
                DecidedBy = table.Column<string>(type: "TEXT", nullable: true),
                DecidedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                Reason = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__form_approvals", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX__form_approvals_FormId_EditRevision",
            table: "_form_approvals",
            columns: new[] { "FormId", "EditRevision" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "_form_approvals");

        migrationBuilder.DropColumn(
            name: "FormApprovalRequired",
            table: "_settings");

        migrationBuilder.DropColumn(
            name: "DecidedAt",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "DecidedBy",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "Decision",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "FormId",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "PublishedRevision",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "ReceiptId",
            table: "_action_runs");
    }
}
