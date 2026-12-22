using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mail.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FileServiceAttachments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [mail].[EmailAttachment] WHERE [StorageKind] = 'report'");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment");

            migrationBuilder.AlterColumn<string>(
                name: "StorageKind",
                schema: "mail",
                table: "EmailAttachment",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(10)",
                oldUnicode: false,
                oldMaxLength: 10);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAt",
                schema: "mail",
                table: "EmailAttachment",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Sha256",
                schema: "mail",
                table: "EmailAttachment",
                type: "char(64)",
                unicode: false,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment",
                sql: "[StorageKind] IN ('disk', 'fileservice')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // El esquema anterior no admite 'fileservice' (varchar(10) y check): se pierden esas referencias.
            migrationBuilder.Sql("DELETE FROM [mail].[EmailAttachment] WHERE [StorageKind] = 'fileservice'");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment");

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                schema: "mail",
                table: "EmailAttachment");

            migrationBuilder.DropColumn(
                name: "Sha256",
                schema: "mail",
                table: "EmailAttachment");

            migrationBuilder.AlterColumn<string>(
                name: "StorageKind",
                schema: "mail",
                table: "EmailAttachment",
                type: "varchar(10)",
                unicode: false,
                maxLength: 10,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(20)",
                oldUnicode: false,
                oldMaxLength: 20);

            migrationBuilder.AddCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment",
                sql: "[StorageKind] IN ('disk', 'report')");
        }
    }
}
