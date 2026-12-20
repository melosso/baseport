using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261219213818_Apps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "RevokedAt",
            table: "_form_releases",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "AppReleaseId",
            table: "_form_receipts",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PlacementId",
            table: "_form_receipts",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "_app_members",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                AppId = table.Column<string>(type: "TEXT", nullable: false),
                UserId = table.Column<string>(type: "TEXT", nullable: false),
                ScreensJson = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__app_members", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "_app_pins",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                AppId = table.Column<string>(type: "TEXT", nullable: false),
                ReleaseId = table.Column<string>(type: "TEXT", nullable: false),
                PlacementId = table.Column<string>(type: "TEXT", nullable: false),
                FormId = table.Column<string>(type: "TEXT", nullable: false),
                FormReleaseId = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__app_pins", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "_app_releases",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                AppId = table.Column<string>(type: "TEXT", nullable: false),
                Version = table.Column<int>(type: "INTEGER", nullable: false),
                DocumentJson = table.Column<string>(type: "TEXT", nullable: false),
                PublisherId = table.Column<string>(type: "TEXT", nullable: true),
                PublishedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__app_releases", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "_apps",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                DraftJson = table.Column<string>(type: "TEXT", nullable: false),
                ActiveReleaseId = table.Column<string>(type: "TEXT", nullable: true),
                EditRevision = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__apps", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX__app_members_AppId_UserId",
            table: "_app_members",
            columns: new[] { "AppId", "UserId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX__app_pins_FormId_FormReleaseId",
            table: "_app_pins",
            columns: new[] { "FormId", "FormReleaseId" });

        migrationBuilder.CreateIndex(
            name: "IX__app_pins_ReleaseId_PlacementId",
            table: "_app_pins",
            columns: new[] { "ReleaseId", "PlacementId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX__app_releases_AppId_Version",
            table: "_app_releases",
            columns: new[] { "AppId", "Version" },
            unique: true);

        // Forms that are already withdrawn stay closed to apps, whichever version an author picks.
        migrationBuilder.Sql("""UPDATE "_form_releases" SET "RevokedAt" = CURRENT_TIMESTAMP WHERE "FormId" NOT IN (SELECT "Id" FROM "_forms" WHERE "IsPublished")""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "_app_members");

        migrationBuilder.DropTable(
            name: "_app_pins");

        migrationBuilder.DropTable(
            name: "_app_releases");

        migrationBuilder.DropTable(
            name: "_apps");

        migrationBuilder.DropColumn(
            name: "RevokedAt",
            table: "_form_releases");

        migrationBuilder.DropColumn(
            name: "AppReleaseId",
            table: "_form_receipts");

        migrationBuilder.DropColumn(
            name: "PlacementId",
            table: "_form_receipts");
    }
}
