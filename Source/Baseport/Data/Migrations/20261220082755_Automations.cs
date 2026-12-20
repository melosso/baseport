using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261220082755_Automations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DraftJson",
            table: "_actions",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "NextRunAt",
            table: "_actions",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SecretHash",
            table: "_actions",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "StateJson",
            table: "_action_runs",
            type: "TEXT",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "TriggerDigest",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TriggerKey",
            table: "_action_runs",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "_action_traces",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                RunId = table.Column<string>(type: "TEXT", nullable: false),
                StepId = table.Column<string>(type: "TEXT", nullable: false),
                Item = table.Column<int>(type: "INTEGER", nullable: true),
                Attempt = table.Column<int>(type: "INTEGER", nullable: false),
                Result = table.Column<string>(type: "TEXT", nullable: false),
                InputJson = table.Column<string>(type: "TEXT", nullable: false),
                OutputJson = table.Column<string>(type: "TEXT", nullable: false),
                Error = table.Column<string>(type: "TEXT", nullable: false),
                DurationMs = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__action_traces", x => x.Id);
                table.ForeignKey(
                    name: "FK__action_traces__action_runs_RunId",
                    column: x => x.RunId,
                    principalTable: "_action_runs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "_action_versions",
            columns: table => new
            {
                Id = table.Column<string>(type: "TEXT", nullable: false),
                ActionId = table.Column<string>(type: "TEXT", nullable: false),
                Version = table.Column<int>(type: "INTEGER", nullable: false),
                Hash = table.Column<string>(type: "TEXT", nullable: false),
                DefinitionJson = table.Column<string>(type: "TEXT", nullable: false),
                CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK__action_versions", x => x.Id);
                table.ForeignKey(
                    name: "FK__action_versions__actions_ActionId",
                    column: x => x.ActionId,
                    principalTable: "_actions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX__action_runs_ActionDefId_TriggerKey",
            table: "_action_runs",
            columns: new[] { "ActionDefId", "TriggerKey" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX__action_traces_RunId_CreatedAt",
            table: "_action_traces",
            columns: new[] { "RunId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX__action_versions_ActionId_Version",
            table: "_action_versions",
            columns: new[] { "ActionId", "Version" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "_action_traces");

        migrationBuilder.DropTable(
            name: "_action_versions");

        migrationBuilder.DropIndex(
            name: "IX__action_runs_ActionDefId_TriggerKey",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "DraftJson",
            table: "_actions");

        migrationBuilder.DropColumn(
            name: "NextRunAt",
            table: "_actions");

        migrationBuilder.DropColumn(
            name: "SecretHash",
            table: "_actions");

        migrationBuilder.DropColumn(
            name: "StateJson",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "TriggerDigest",
            table: "_action_runs");

        migrationBuilder.DropColumn(
            name: "TriggerKey",
            table: "_action_runs");
    }
}
