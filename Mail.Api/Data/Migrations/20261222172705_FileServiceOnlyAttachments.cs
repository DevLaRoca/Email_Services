using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mail.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FileServiceOnlyAttachments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE [mail].[EmailMessage] SET [Status] = 'Cancelled' WHERE [Status] IN ('Queued','Sending') AND EXISTS (SELECT 1 FROM [mail].[EmailAttachment] a WHERE a.[EmailId] = [EmailMessage].[EmailId] AND a.[StorageKind] = 'disk')");

            migrationBuilder.Sql("DELETE FROM [mail].[EmailAttachment] WHERE [StorageKind] = 'disk'");

            migrationBuilder.DropCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment",
                sql: "[StorageKind] IN ('fileservice')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Solo recrea el check: los correos cancelados y las filas 'disk' borradas en Up no se recuperan.
            migrationBuilder.DropCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment");

            migrationBuilder.AddCheckConstraint(
                name: "CK_EmailAttachment_StorageKind",
                schema: "mail",
                table: "EmailAttachment",
                sql: "[StorageKind] IN ('disk', 'fileservice')");
        }
    }
}
