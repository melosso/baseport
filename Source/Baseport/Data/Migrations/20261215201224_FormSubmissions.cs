using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261215201224_FormSubmissions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "_form_attachments",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                RecordId = table.Column<string>(type: "TEXT", nullable: false),
                FieldId = table.Column<string>(type: "TEXT", nullable: false),
                FormId = table.Column<string>(type: "TEXT", nullable: false),
                OwnerId = table.Column<string>(type: "TEXT", nullable: true),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                Content = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__form_attachments", x => x.Id);
                table.ForeignKey(
                    name: "FK__form_attachments__records_RecordId",
                    column: x => x.RecordId,
                    principalTable: "_records",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "_form_receipts",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                FormId = table.Column<string>(type: "TEXT", nullable: false),
                PublishedRevision = table.Column<string>(type: "TEXT", nullable: false),
                RecordId = table.Column<string>(type: "TEXT", nullable: false),
                KeyHash = table.Column<string>(type: "TEXT", nullable: false),
                Digest = table.Column<string>(type: "TEXT", nullable: false),
                RowIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__form_receipts", x => x.Id);
                table.ForeignKey(
                    name: "FK__form_receipts__forms_FormId",
                    column: x => x.FormId,
                    principalTable: "_forms",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX__form_attachments_RecordId",
            table: "_form_attachments",
            column: "RecordId");

        migrationBuilder.CreateIndex(
            name: "IX__form_receipts_FormId",
            table: "_form_receipts",
            column: "FormId");

        migrationBuilder.CreateIndex(
            name: "IX__form_receipts_KeyHash",
            table: "_form_receipts",
            column: "KeyHash",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "_form_attachments");

        migrationBuilder.DropTable(
            name: "_form_receipts");
    }
}
