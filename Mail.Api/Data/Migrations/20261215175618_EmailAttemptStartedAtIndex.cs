using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mail.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmailAttemptStartedAtIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_EmailAttempt_StartedAt",
                schema: "mail",
                table: "EmailAttempt",
                column: "StartedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EmailAttempt_StartedAt",
                schema: "mail",
                table: "EmailAttempt");
        }
    }
}
