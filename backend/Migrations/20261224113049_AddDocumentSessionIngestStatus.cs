using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DocAI.Migrations;

/// <inheritdoc />
public partial class AddDocumentSessionIngestStatus : Migration
{
    const string LegacySessionId = "__legacy_orphan__";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "error_message",
            table: "documents",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "session_id",
            table: "documents",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "status",
            table: "documents",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "status_updated_at",
            table: "documents",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "now()");

        migrationBuilder.Sql(
            $"""
             INSERT INTO chat_sessions (id, summary, created_at)
             VALUES ('{LegacySessionId}', 'Documents migrated before session-scoped ingest', now())
             ON CONFLICT (id) DO NOTHING;
             UPDATE documents
             SET session_id = '{LegacySessionId}',
                 status = 'Ready',
                 status_updated_at = COALESCE(uploaded_at, now())
             WHERE session_id IS NULL;
             """);

        migrationBuilder.AlterColumn<string>(
            name: "session_id",
            table: "documents",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "status",
            table: "documents",
            type: "text",
            nullable: false,
            defaultValue: "Queued",
            oldClrType: typeof(string),
            oldType: "text",
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_documents_session_id_status",
            table: "documents",
            columns: new[] { "session_id", "status" });

        migrationBuilder.AddForeignKey(
            name: "FK_documents_chat_sessions_session_id",
            table: "documents",
            column: "session_id",
            principalTable: "chat_sessions",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_documents_chat_sessions_session_id",
            table: "documents");

        migrationBuilder.DropIndex(
            name: "IX_documents_session_id_status",
            table: "documents");

        migrationBuilder.DropColumn(
            name: "error_message",
            table: "documents");

        migrationBuilder.DropColumn(
            name: "session_id",
            table: "documents");

        migrationBuilder.DropColumn(
            name: "status",
            table: "documents");

        migrationBuilder.DropColumn(
            name: "status_updated_at",
            table: "documents");
    }
}