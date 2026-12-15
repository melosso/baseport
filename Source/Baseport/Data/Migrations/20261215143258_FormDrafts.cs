using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261215143258_FormDrafts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DraftJson",
            table: "_forms",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EditRevision",
            table: "_forms",
            type: "TEXT",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "PublishedRevision",
            table: "_forms",
            type: "TEXT",
            nullable: false,
            defaultValue: "");
        migrationBuilder.Sql("UPDATE _forms SET EditRevision = Id, PublishedRevision = Id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DraftJson",
            table: "_forms");

        migrationBuilder.DropColumn(
            name: "EditRevision",
            table: "_forms");

        migrationBuilder.DropColumn(
            name: "PublishedRevision",
            table: "_forms");
    }
}
