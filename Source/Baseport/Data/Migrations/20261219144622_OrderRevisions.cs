using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261219144622_OrderRevisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Transitions",
            table: "_fields",
            type: "TEXT",
            nullable: false,
            defaultValue: "");

        migrationBuilder.CreateTable(
            name: "_order_revisions",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                FormId = table.Column<string>(type: "TEXT", nullable: false),
                RecordId = table.Column<string>(type: "TEXT", nullable: false),
                Revision = table.Column<int>(type: "INTEGER", nullable: false),
                ReceiptId = table.Column<string>(type: "TEXT", nullable: false),
                ActorId = table.Column<string>(type: "TEXT", nullable: true),
                AmountsJson = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__order_revisions", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX__order_revisions_ReceiptId",
            table: "_order_revisions",
            column: "ReceiptId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX__order_revisions_RecordId_Revision",
            table: "_order_revisions",
            columns: new[] { "RecordId", "Revision" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "_order_revisions");

        migrationBuilder.DropColumn(
            name: "Transitions",
            table: "_fields");
    }
}
