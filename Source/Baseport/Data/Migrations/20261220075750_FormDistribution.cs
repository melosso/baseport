using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261220075750_FormDistribution : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Distribution",
            table: "_forms",
            type: "TEXT",
            nullable: false,
            defaultValue: "standalone");

        migrationBuilder.AddColumn<bool>(
            name: "IsReleasedToApps",
            table: "_forms",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Distribution",
            table: "_forms");

        migrationBuilder.DropColumn(
            name: "IsReleasedToApps",
            table: "_forms");
    }
}
