using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DocAI.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionDeliverableFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_deliverables_runs_run_id",
                table: "deliverables");

            migrationBuilder.DropIndex(
                name: "IX_deliverables_run_id",
                table: "deliverables");

            migrationBuilder.AlterColumn<string>(
                name: "run_id",
                table: "deliverables",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "message_id",
                table: "deliverables",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "report_id",
                table: "deliverables",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "session_id",
                table: "deliverables",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_deliverables_report_id",
                table: "deliverables",
                column: "report_id",
                unique: true,
                filter: "report_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_deliverables_run_id",
                table: "deliverables",
                column: "run_id",
                unique: true,
                filter: "run_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_deliverables_session_id_message_id_created_at",
                table: "deliverables",
                columns: new[] { "session_id", "message_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_deliverables_report_id",
                table: "deliverables");

            migrationBuilder.DropIndex(
                name: "IX_deliverables_run_id",
                table: "deliverables");

            migrationBuilder.DropIndex(
                name: "IX_deliverables_session_id_message_id_created_at",
                table: "deliverables");

            migrationBuilder.DropColumn(
                name: "message_id",
                table: "deliverables");

            migrationBuilder.DropColumn(
                name: "report_id",
                table: "deliverables");

            migrationBuilder.DropColumn(
                name: "session_id",
                table: "deliverables");

            migrationBuilder.AlterColumn<string>(
                name: "run_id",
                table: "deliverables",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_deliverables_run_id",
                table: "deliverables",
                column: "run_id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_deliverables_runs_run_id",
                table: "deliverables",
                column: "run_id",
                principalTable: "runs",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
