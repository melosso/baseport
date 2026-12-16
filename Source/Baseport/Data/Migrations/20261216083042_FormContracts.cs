using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261216083042_FormContracts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ContractJson",
            table: "_forms",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ContractJson",
            table: "_form_releases",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ContractJson",
            table: "_forms");

        migrationBuilder.DropColumn(
            name: "ContractJson",
            table: "_form_releases");
    }
}
