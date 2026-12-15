using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261215203639_ActionCheckpoints : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "NextStep",
            table: "_action_runs",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "RequestHash",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "StepsHash",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "NextStep",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "RequestHash",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "StepsHash",
            table: "_action_runs");
    }
}
