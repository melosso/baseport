using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261215203842_FormReleases : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK__form_receipts__forms_FormId",
            table: "_form_receipts");

        migrationBuilder.DropIndex(
            name: "IX__form_receipts_FormId",
            table: "_form_receipts");

        migrationBuilder.AddColumn<string>(
            name: "DraftAuthorId",
            table: "_forms",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "_form_releases",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                FormId = table.Column<string>(type: "TEXT", nullable: false),
                TableId = table.Column<string>(type: "TEXT", nullable: false),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Version = table.Column<int>(type: "INTEGER", nullable: false),
                PublishedRevision = table.Column<string>(type: "TEXT", nullable: false),
                AuthorId = table.Column<string>(type: "TEXT", nullable: true),
                PublisherId = table.Column<string>(type: "TEXT", nullable: true),
                PublishedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                Summary = table.Column<string>(type: "TEXT", nullable: false),
                DocumentJson = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__form_releases", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX__form_receipts_FormId_PublishedRevision",
            table: "_form_receipts",
            columns: new[] { "FormId", "PublishedRevision" });

        migrationBuilder.CreateIndex(
            name: "IX__form_releases_FormId_PublishedRevision",
            table: "_form_releases",
            columns: new[] { "FormId", "PublishedRevision" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX__form_releases_FormId_Version",
            table: "_form_releases",
            columns: new[] { "FormId", "Version" },
            unique: true);

        // The editable draft and its timestamp say nothing about the live release.
        migrationBuilder.Sql("""
            INSERT INTO _form_releases (Id, FormId, TableId, Kind, Version, PublishedRevision, Summary, DocumentJson)
            SELECT lower(hex(randomblob(6))), Id, TableId, Kind, 1, PublishedRevision, 'Existing publication',
                   json_object(
                       'version', 1, 'title', Title, 'description', Description,
                       'actions', json(CASE
                           WHEN Kind = 'list' THEN '[]'
                           WHEN lower(replace(Actions, ' ', '')) = 'lookup,submit' THEN '["lookup","submit"]'
                           WHEN lower(replace(Actions, ' ', '')) = 'submit,lookup' THEN '["submit","lookup"]'
                           WHEN lower(trim(Actions)) = 'lookup' THEN '["lookup"]'
                           ELSE '["submit"]' END),
                       'isReadOnly', json(CASE WHEN IsReadOnly THEN 'true' ELSE 'false' END),
                       'layout', json(CASE WHEN json_valid(LayoutJson) THEN LayoutJson ELSE json_quote(LayoutJson) END),
                       'config', json(CASE WHEN json_valid(ConfigJson) THEN ConfigJson ELSE json_quote(ConfigJson) END))
            FROM _forms WHERE IsPublished;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "_form_releases");

        migrationBuilder.DropIndex(
            name: "IX__form_receipts_FormId_PublishedRevision",
            table: "_form_receipts");

        migrationBuilder.DropColumn(
            name: "DraftAuthorId",
            table: "_forms");

        migrationBuilder.CreateIndex(
            name: "IX__form_receipts_FormId",
            table: "_form_receipts",
            column: "FormId");

        migrationBuilder.AddForeignKey(
            name: "FK__form_receipts__forms_FormId",
            table: "_form_receipts",
            column: "FormId",
            principalTable: "_forms",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }
}
