using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261220092239_Reviews : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "_reviews",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                RunId = table.Column<string>(type: "TEXT", nullable: false),
                ActionId = table.Column<string>(type: "TEXT", nullable: false),
                StepId = table.Column<string>(type: "TEXT", nullable: false),
                TableId = table.Column<string>(type: "TEXT", nullable: false),
                RecordId = table.Column<string>(type: "TEXT", nullable: false),
                LinesTableId = table.Column<string>(type: "TEXT", nullable: true),
                AssigneeId = table.Column<string>(type: "TEXT", nullable: false),
                RequesterId = table.Column<string>(type: "TEXT", nullable: true),
                Scope = table.Column<string>(type: "TEXT", nullable: true),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                Digest = table.Column<string>(type: "TEXT", nullable: false),
                Status = table.Column<string>(type: "TEXT", nullable: false),
                Reason = table.Column<string>(type: "TEXT", nullable: false),
                DecidedBy = table.Column<string>(type: "TEXT", nullable: true),
                DecidedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                DecisionKey = table.Column<string>(type: "TEXT", nullable: true),
                DecisionDigest = table.Column<string>(type: "TEXT", nullable: true),
                ExpireMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                DueAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                RemindAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                CheckedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__reviews", x => x.Id);
                table.ForeignKey(
                    name: "FK__reviews__action_runs_RunId",
                    column: x => x.RunId,
                    principalTable: "_action_runs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX__reviews_ActionId_StepId_RecordId",
            table: "_reviews",
            columns: new[] { "ActionId", "StepId", "RecordId" },
            unique: true,
            filter: "\"Status\" IN ('pending', 'returned')");

        migrationBuilder.CreateIndex(
            name: "IX__reviews_AssigneeId_Status",
            table: "_reviews",
            columns: new[] { "AssigneeId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX__reviews_RequesterId",
            table: "_reviews",
            column: "RequesterId");

        migrationBuilder.CreateIndex(
            name: "IX__reviews_RunId",
            table: "_reviews",
            column: "RunId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "_reviews");
    }
}
