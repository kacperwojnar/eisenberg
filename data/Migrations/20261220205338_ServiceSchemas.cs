using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Eisenberg.Data.Migrations
{
    /// <inheritdoc />
    public partial class ServiceSchemas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "activity");

            migrationBuilder.EnsureSchema(
                name: "forms");

            migrationBuilder.EnsureSchema(
                name: "documents");

            migrationBuilder.EnsureSchema(
                name: "fill");

            migrationBuilder.EnsureSchema(
                name: "identity");

            migrationBuilder.EnsureSchema(
                name: "messaging");

            migrationBuilder.EnsureSchema(
                name: "records");

            migrationBuilder.RenameTable(
                name: "Users",
                newName: "Users",
                newSchema: "identity");

            migrationBuilder.RenameTable(
                name: "UsageEvents",
                newName: "UsageEvents",
                newSchema: "activity");

            migrationBuilder.RenameTable(
                name: "SettingsMismatches",
                newName: "SettingsMismatches",
                newSchema: "identity");

            migrationBuilder.RenameTable(
                name: "RunArtifacts",
                newName: "RunArtifacts",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "Reinterpretations",
                newName: "Reinterpretations",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "RecordsChanges",
                newName: "RecordsChanges",
                newSchema: "records");

            migrationBuilder.RenameTable(
                name: "RecordRebuilds",
                newName: "RecordRebuilds",
                newSchema: "records");

            migrationBuilder.RenameTable(
                name: "RecordMigrations",
                newName: "RecordMigrations",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "ProcessedKafkaEvents",
                newName: "ProcessedKafkaEvents",
                newSchema: "messaging");

            migrationBuilder.RenameTable(
                name: "OutboxState",
                newName: "OutboxState",
                newSchema: "messaging");

            migrationBuilder.RenameTable(
                name: "OutboxMessage",
                newName: "OutboxMessage",
                newSchema: "messaging");

            migrationBuilder.RenameTable(
                name: "Organizations",
                newName: "Organizations",
                newSchema: "identity");

            migrationBuilder.RenameTable(
                name: "ModelVersions",
                newName: "ModelVersions",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "Memberships",
                newName: "Memberships",
                newSchema: "identity");

            migrationBuilder.RenameTable(
                name: "KafkaOutbox",
                newName: "KafkaOutbox",
                newSchema: "messaging");

            migrationBuilder.RenameTable(
                name: "InterpretationRuns",
                newName: "InterpretationRuns",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "Instances",
                newName: "Instances",
                newSchema: "records");

            migrationBuilder.RenameTable(
                name: "InboxState",
                newName: "InboxState",
                newSchema: "messaging");

            migrationBuilder.RenameTable(
                name: "GlobalContentUnderstanding",
                newName: "GlobalContentUnderstanding",
                newSchema: "identity");

            migrationBuilder.RenameTable(
                name: "Forms",
                newName: "Forms",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "FormPublications",
                newName: "FormPublications",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "FormChangeReports",
                newName: "FormChangeReports",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "FillSessions",
                newName: "FillSessions",
                newSchema: "fill");

            migrationBuilder.RenameTable(
                name: "FilledForms",
                newName: "FilledForms",
                newSchema: "fill");

            migrationBuilder.RenameTable(
                name: "Files",
                newName: "Files",
                newSchema: "documents");

            migrationBuilder.RenameTable(
                name: "ChoiceLists",
                newName: "ChoiceLists",
                newSchema: "forms");

            migrationBuilder.RenameTable(
                name: "AuditEntries",
                newName: "AuditEntries",
                newSchema: "activity");

            migrationBuilder.RenameTable(
                name: "AdminNotices",
                newName: "AdminNotices",
                newSchema: "activity");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameTable(
                name: "Users",
                schema: "identity",
                newName: "Users");

            migrationBuilder.RenameTable(
                name: "UsageEvents",
                schema: "activity",
                newName: "UsageEvents");

            migrationBuilder.RenameTable(
                name: "SettingsMismatches",
                schema: "identity",
                newName: "SettingsMismatches");

            migrationBuilder.RenameTable(
                name: "RunArtifacts",
                schema: "forms",
                newName: "RunArtifacts");

            migrationBuilder.RenameTable(
                name: "Reinterpretations",
                schema: "forms",
                newName: "Reinterpretations");

            migrationBuilder.RenameTable(
                name: "RecordsChanges",
                schema: "records",
                newName: "RecordsChanges");

            migrationBuilder.RenameTable(
                name: "RecordRebuilds",
                schema: "records",
                newName: "RecordRebuilds");

            migrationBuilder.RenameTable(
                name: "RecordMigrations",
                schema: "forms",
                newName: "RecordMigrations");

            migrationBuilder.RenameTable(
                name: "ProcessedKafkaEvents",
                schema: "messaging",
                newName: "ProcessedKafkaEvents");

            migrationBuilder.RenameTable(
                name: "OutboxState",
                schema: "messaging",
                newName: "OutboxState");

            migrationBuilder.RenameTable(
                name: "OutboxMessage",
                schema: "messaging",
                newName: "OutboxMessage");

            migrationBuilder.RenameTable(
                name: "Organizations",
                schema: "identity",
                newName: "Organizations");

            migrationBuilder.RenameTable(
                name: "ModelVersions",
                schema: "forms",
                newName: "ModelVersions");

            migrationBuilder.RenameTable(
                name: "Memberships",
                schema: "identity",
                newName: "Memberships");

            migrationBuilder.RenameTable(
                name: "KafkaOutbox",
                schema: "messaging",
                newName: "KafkaOutbox");

            migrationBuilder.RenameTable(
                name: "InterpretationRuns",
                schema: "forms",
                newName: "InterpretationRuns");

            migrationBuilder.RenameTable(
                name: "Instances",
                schema: "records",
                newName: "Instances");

            migrationBuilder.RenameTable(
                name: "InboxState",
                schema: "messaging",
                newName: "InboxState");

            migrationBuilder.RenameTable(
                name: "GlobalContentUnderstanding",
                schema: "identity",
                newName: "GlobalContentUnderstanding");

            migrationBuilder.RenameTable(
                name: "Forms",
                schema: "forms",
                newName: "Forms");

            migrationBuilder.RenameTable(
                name: "FormPublications",
                schema: "forms",
                newName: "FormPublications");

            migrationBuilder.RenameTable(
                name: "FormChangeReports",
                schema: "forms",
                newName: "FormChangeReports");

            migrationBuilder.RenameTable(
                name: "FillSessions",
                schema: "fill",
                newName: "FillSessions");

            migrationBuilder.RenameTable(
                name: "FilledForms",
                schema: "fill",
                newName: "FilledForms");

            migrationBuilder.RenameTable(
                name: "Files",
                schema: "documents",
                newName: "Files");

            migrationBuilder.RenameTable(
                name: "ChoiceLists",
                schema: "forms",
                newName: "ChoiceLists");

            migrationBuilder.RenameTable(
                name: "AuditEntries",
                schema: "activity",
                newName: "AuditEntries");

            migrationBuilder.RenameTable(
                name: "AdminNotices",
                schema: "activity",
                newName: "AdminNotices");
        }
    }
}
