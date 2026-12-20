using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Baseport.Data.Migrations;

/// <inheritdoc />
public partial class _20261219120306_PrivateBuckets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "BucketId",
            table: "_form_attachments",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ObjectKey",
            table: "_form_attachments",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Sha256",
            table: "_form_attachments",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "Size",
            table: "_form_attachments",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<bool>(
            name: "IsPrivate",
            table: "_buckets",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.Sql("UPDATE _form_attachments SET Size = length(Content);");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "BucketId",
            table: "_form_attachments");

        migrationBuilder.DropColumn(
            name: "ObjectKey",
            table: "_form_attachments");

        migrationBuilder.DropColumn(
            name: "Sha256",
            table: "_form_attachments");

        migrationBuilder.DropColumn(
            name: "Size",
            table: "_form_attachments");

        migrationBuilder.DropColumn(
            name: "IsPrivate",
            table: "_buckets");
    }
}
