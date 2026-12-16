using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261216084708_FormEdits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ActorId",
            table: "_form_receipts",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ResultTag",
            table: "_form_receipts",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ActorId",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ActorId",
            table: "_form_receipts");

        migrationBuilder.DropColumn(
            name: "ResultTag",
            table: "_form_receipts");

        migrationBuilder.DropColumn(
            name: "ActorId",
            table: "_action_runs");
    }
}
