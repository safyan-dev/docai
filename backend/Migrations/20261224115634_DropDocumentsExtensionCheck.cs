using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DocAI.Migrations
{
    /// <inheritdoc />
    public partial class DropDocumentsExtensionCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "documents_supported_extension",
                table: "documents");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "documents_supported_extension",
                table: "documents",
                sql: "name ~* '\\.(txt|md)$'");
        }
    }
}
