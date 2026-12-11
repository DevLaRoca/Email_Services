using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mail.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "mail");

            migrationBuilder.CreateTable(
                name: "ApiClient",
                schema: "mail",
                columns: table => new
                {
                    ApiClientId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SourceApp = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    KeyHash = table.Column<byte[]>(type: "varbinary(32)", nullable: false),
                    CanSend = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CanAdmin = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    FromAddress = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    FromName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    MaxPerMinute = table.Column<int>(type: "int", nullable: true),
                    Active = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiClient", x => x.ApiClientId);
                });

            migrationBuilder.CreateTable(
                name: "EmailTemplate",
                schema: "mail",
                columns: table => new
                {
                    TemplateId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    LegacyTemplateId = table.Column<int>(type: "int", nullable: true),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    Html = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    DefaultTo = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DefaultCc = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DefaultBcc = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Active = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    UpdatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailTemplate", x => x.TemplateId);
                });

            migrationBuilder.CreateTable(
                name: "EmailMessage",
                schema: "mail",
                columns: table => new
                {
                    EmailId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    SourceApp = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ApiClientId = table.Column<int>(type: "int", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TemplateId = table.Column<int>(type: "int", nullable: true),
                    FromAddress = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    FromName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Subject = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Layout = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, defaultValue: "corporativo"),
                    Signature = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Sensitive = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, defaultValue: "Queued"),
                    Priority = table.Column<byte>(type: "tinyint", nullable: false, defaultValue: (byte)1),
                    Attempts = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    NextAttemptAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    SendingStartedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    SentAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    CorrelationId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    LastErrorCode = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    LastErrorMessage = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    TestModeActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    Metadata = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailMessage", x => x.EmailId);
                    table.CheckConstraint("CK_EmailMessage_Layout", "[Layout] IN ('corporativo', 'ninguno')");
                    table.CheckConstraint("CK_EmailMessage_Metadata", "[Metadata] IS NULL OR ISJSON([Metadata]) = 1");
                    table.CheckConstraint("CK_EmailMessage_Priority", "[Priority] IN (0, 1, 2)");
                    table.CheckConstraint("CK_EmailMessage_Status", "[Status] IN ('Queued', 'Sending', 'Sent', 'PartiallySent', 'Failed', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_EmailMessage_ApiClient",
                        column: x => x.ApiClientId,
                        principalSchema: "mail",
                        principalTable: "ApiClient",
                        principalColumn: "ApiClientId");
                    table.ForeignKey(
                        name: "FK_EmailMessage_EmailTemplate",
                        column: x => x.TemplateId,
                        principalSchema: "mail",
                        principalTable: "EmailTemplate",
                        principalColumn: "TemplateId");
                });

            migrationBuilder.CreateTable(
                name: "EmailAttachment",
                schema: "mail",
                columns: table => new
                {
                    EmailAttachmentId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmailId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    Inline = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    ContentId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    StorageKind = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    StorageRef = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    PurgedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailAttachment", x => x.EmailAttachmentId);
                    table.CheckConstraint("CK_EmailAttachment_Inline", "[Inline] = 0 OR [ContentId] IS NOT NULL");
                    table.CheckConstraint("CK_EmailAttachment_StorageKind", "[StorageKind] IN ('disk', 'report')");
                    table.ForeignKey(
                        name: "FK_EmailAttachment_EmailMessage",
                        column: x => x.EmailId,
                        principalSchema: "mail",
                        principalTable: "EmailMessage",
                        principalColumn: "EmailId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmailAttempt",
                schema: "mail",
                columns: table => new
                {
                    EmailAttemptId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmailId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ElapsedMs = table.Column<int>(type: "int", nullable: false),
                    Result = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    SmtpStatus = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailAttempt", x => x.EmailAttemptId);
                    table.CheckConstraint("CK_EmailAttempt_Result", "[Result] IN ('Sent', 'PartiallySent', 'TransientError', 'PermanentError')");
                    table.ForeignKey(
                        name: "FK_EmailAttempt_EmailMessage",
                        column: x => x.EmailId,
                        principalSchema: "mail",
                        principalTable: "EmailMessage",
                        principalColumn: "EmailId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmailRecipient",
                schema: "mail",
                columns: table => new
                {
                    EmailRecipientId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmailId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Address = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    Kind = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false, defaultValue: "Pending"),
                    SmtpStatus = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailRecipient", x => x.EmailRecipientId);
                    table.CheckConstraint("CK_EmailRecipient_Kind", "[Kind] IN ('to', 'cc', 'bcc')");
                    table.CheckConstraint("CK_EmailRecipient_Status", "[Status] IN ('Pending', 'Sent', 'Invalid', 'Rejected')");
                    table.ForeignKey(
                        name: "FK_EmailRecipient_EmailMessage",
                        column: x => x.EmailId,
                        principalSchema: "mail",
                        principalTable: "EmailMessage",
                        principalColumn: "EmailId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApiClient_SourceApp",
                schema: "mail",
                table: "ApiClient",
                column: "SourceApp");

            migrationBuilder.CreateIndex(
                name: "UQ_ApiClient_KeyHash",
                schema: "mail",
                table: "ApiClient",
                column: "KeyHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailAttachment_EmailId",
                schema: "mail",
                table: "EmailAttachment",
                column: "EmailId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailAttempt_EmailId",
                schema: "mail",
                table: "EmailAttempt",
                column: "EmailId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessage_ApiClientId",
                schema: "mail",
                table: "EmailMessage",
                column: "ApiClientId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessage_CreatedAt",
                schema: "mail",
                table: "EmailMessage",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessage_Queue",
                schema: "mail",
                table: "EmailMessage",
                columns: new[] { "Status", "Priority", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessage_SourceApp_CreatedAt",
                schema: "mail",
                table: "EmailMessage",
                columns: new[] { "SourceApp", "CreatedAt" })
                .Annotation("SqlServer:Include", new[] { "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessage_TemplateId",
                schema: "mail",
                table: "EmailMessage",
                column: "TemplateId");

            migrationBuilder.CreateIndex(
                name: "UQ_EmailMessage_SourceApp_IdempotencyKey",
                schema: "mail",
                table: "EmailMessage",
                columns: new[] { "SourceApp", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailRecipient_Address",
                schema: "mail",
                table: "EmailRecipient",
                column: "Address");

            migrationBuilder.CreateIndex(
                name: "IX_EmailRecipient_EmailId",
                schema: "mail",
                table: "EmailRecipient",
                column: "EmailId");

            migrationBuilder.CreateIndex(
                name: "UQ_EmailTemplate_Key",
                schema: "mail",
                table: "EmailTemplate",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_EmailTemplate_LegacyTemplateId",
                schema: "mail",
                table: "EmailTemplate",
                column: "LegacyTemplateId",
                unique: true,
                filter: "[LegacyTemplateId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmailAttachment",
                schema: "mail");

            migrationBuilder.DropTable(
                name: "EmailAttempt",
                schema: "mail");

            migrationBuilder.DropTable(
                name: "EmailRecipient",
                schema: "mail");

            migrationBuilder.DropTable(
                name: "EmailMessage",
                schema: "mail");

            migrationBuilder.DropTable(
                name: "ApiClient",
                schema: "mail");

            migrationBuilder.DropTable(
                name: "EmailTemplate",
                schema: "mail");
        }
    }
}
