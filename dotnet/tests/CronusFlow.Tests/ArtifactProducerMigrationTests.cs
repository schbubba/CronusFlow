using System.Text;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.App.Web.Uploads;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Artifacts;

namespace CronusFlow.Tests;

/// <summary>
/// Artifact producer and owner metadata: schema constraints, legacy
/// backfill and compatibility with existing artifact APIs and uploads.
/// </summary>
public sealed class ArtifactProducerMigrationTests
{
    private const string CreatedAt = "2026-01-01T00:00:00.0000000+00:00";

    [Fact]
    public void Fresh_schema_enforces_producer_and_owner_scope()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Constraints", null);
            using var connection = Open(database);

            Assert.Throws<SqliteException>(() => InsertRow(
                connection, "both-owner", project.ProjectId, "org_a",
                ArtifactProducerKinds.ReportGeneration, null, null, null, "gen_1"));
            Assert.Throws<SqliteException>(() => InsertRow(
                connection, "no-owner", null, null,
                ArtifactProducerKinds.ReportGeneration, null, null, null, "gen_1"));
            Assert.Throws<SqliteException>(() => InsertRow(
                connection, "report-no-generation", project.ProjectId, null,
                ArtifactProducerKinds.ReportGeneration, null, null, null, null));
            Assert.Throws<SqliteException>(() => InsertRow(
                connection, "report-with-run", project.ProjectId, null,
                ArtifactProducerKinds.ReportGeneration, "run_a", "outline", 1, "gen_1"));
            Assert.Throws<SqliteException>(() => InsertRow(
                connection, "workflow-no-run", project.ProjectId, null,
                ArtifactProducerKinds.WorkflowStep, null, null, null, null));
            Assert.Throws<SqliteException>(() => InsertRow(
                connection, "workflow-with-generation", project.ProjectId, null,
                ArtifactProducerKinds.WorkflowStep, "run_a", "outline", 1, "gen_1"));

            InsertRow(
                connection,
                "upload-row",
                project.ProjectId,
                null,
                ArtifactProducerKinds.Upload,
                null,
                null,
                null,
                null);
            InsertRow(
                connection,
                "org-report",
                null,
                "org_a",
                ArtifactProducerKinds.ReportGeneration,
                null,
                null,
                null,
                "gen_org");
            using var verify = connection.CreateCommand();
            verify.CommandText = """
                SELECT producer_kind, project_id, organization_id, report_generation_id
                FROM project_artifacts WHERE artifact_id = 'upload-row'
                UNION ALL
                SELECT producer_kind, project_id, organization_id, report_generation_id
                FROM project_artifacts WHERE artifact_id = 'org-report';
                """;
            using var reader = verify.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(ArtifactProducerKinds.Upload, reader.GetString(0));
            Assert.Equal(project.ProjectId, reader.GetString(1));
            Assert.True(reader.IsDBNull(2));
            Assert.True(reader.IsDBNull(3));
            Assert.True(reader.Read());
            Assert.Equal(ArtifactProducerKinds.ReportGeneration, reader.GetString(0));
            Assert.True(reader.IsDBNull(1));
            Assert.Equal("org_a", reader.GetString(2));
            Assert.Equal("gen_org", reader.GetString(3));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Legacy_project_artifact_schema_fails_closed_and_preserves_rows()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Legacy rows", null);
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_a",
                "outline",
                """{"title":"A"}""");
            var family = WorkflowRunStore.FamilyId("artifact-test", "outline");
            store.RecordArtifactDecision(
                project.ProjectId,
                family,
                1,
                "approved",
                "Looks good",
                "reviewer");
            store.AddArtifactRating(project.ProjectId, family, 1, 5, "Strong", "reviewer");
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_b",
                "outline",
                """{"title":"B"}""");
            ConvertToLegacyProjectArtifacts(database);
            SqliteConnection.ClearAllPools();

            var exception = Assert.Throws<InvalidOperationException>(
                () => new WorkflowRunStore(database));
            Assert.Contains("project_artifacts", exception.Message, StringComparison.Ordinal);
            Assert.Contains("organization_id", exception.Message, StringComparison.Ordinal);

            using (var connection = Open(database))
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT COUNT(*) FROM project_artifacts
                    WHERE project_id = $project AND artifact_id = $family;
                    """;
                command.Parameters.AddWithValue("$project", project.ProjectId);
                command.Parameters.AddWithValue("$family", family);
                Assert.Equal(2L, command.ExecuteScalar());
                command.CommandText = "SELECT COUNT(*) FROM artifact_decisions WHERE artifact_id = $family;";
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$family", family);
                Assert.Equal(1L, command.ExecuteScalar());
                command.CommandText = "PRAGMA table_info(project_artifacts);";
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    columns.Add(reader.GetString(1));
                }

                Assert.DoesNotContain("organization_id", columns);
                Assert.DoesNotContain("producer_kind", columns);
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Existing_upload_listing_and_content_remain_compatible()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Uploads", null);
            var uploads = new ProjectUploadStore(database);
            var uploadBytes = Encoding.UTF8.GetBytes("# Brief\n");
            var uploadRelative = $"projects/{project.ProjectId}/uploads/brief.md";
            var uploadPath = Path.Combine(
                root,
                uploadRelative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(uploadPath)!);
            File.WriteAllBytes(uploadPath, uploadBytes);
            uploads.Add(new ProjectUploadRecord(
                project.ProjectId,
                "upload_brief",
                "brief.md",
                "text/markdown",
                uploadBytes.LongLength,
                uploadRelative,
                DateTimeOffset.UtcNow));

            store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-family",
                "gen_1",
                "report",
                "application/pdf",
                "report.pdf",
                Encoding.UTF8.GetBytes("%PDF-1.4 report"),
                DateTimeOffset.UtcNow);
            var api = new ArtifactApi(store, projects, uploads);
            var list = api.List(project.ProjectId)!;
            Assert.Equal(2, list.Total);
            var uploadFamily = Assert.Single(
                list.Families,
                family => family.ArtifactId == "upload_brief");
            Assert.Equal("upload", uploadFamily.ArtifactType);
            Assert.Equal(1, uploadFamily.Versions[0].Version);
            Assert.NotNull(api.Get(project.ProjectId, "upload_brief", 1));
            var content = api.Content(project.ProjectId, "upload_brief", 1);
            Assert.NotNull(content);
            Assert.Equal(uploadBytes, content!.Bytes);
            Assert.Equal("brief.md", content.FileName);
        }
        finally
        {
            Delete(root);
        }
    }

    private static void InsertRow(
        SqliteConnection connection,
        string artifactId,
        string? projectId,
        string? organizationId,
        string producerKind,
        string? runId,
        string? stepId,
        int? attempt,
        string? reportGenerationId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO project_artifacts (
                project_id, organization_id, artifact_id, version, artifact_type,
                status, content_hash, run_id, step_id, attempt, created_at, slot,
                producer_kind, report_generation_id, media_type, byte_length,
                relative_path, file_name)
            VALUES (
                $project, $organization, $artifact, 1, 'report', 'draft', NULL,
                $run, $step, $attempt, $created, '', $producer, $generation,
                'application/pdf', 1, 'test', NULL);
            """;
        command.Parameters.AddWithValue(
            "$project",
            (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$organization",
            (object?)organizationId ?? DBNull.Value);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$run", (object?)runId ?? DBNull.Value);
        command.Parameters.AddWithValue("$step", (object?)stepId ?? DBNull.Value);
        command.Parameters.AddWithValue("$attempt", (object?)attempt ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", CreatedAt);
        command.Parameters.AddWithValue("$producer", producerKind);
        command.Parameters.AddWithValue(
            "$generation",
            (object?)reportGenerationId ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static void ConvertToLegacyProjectArtifacts(string database)
    {
        using var connection = Open(database);
        using var command = connection.CreateCommand();
        command.CommandText = """
            DROP TABLE IF EXISTS project_artifacts_legacy;
            CREATE TABLE project_artifacts_legacy (
                project_id TEXT NOT NULL,
                artifact_id TEXT NOT NULL,
                version INTEGER NOT NULL,
                artifact_type TEXT NOT NULL,
                status TEXT NOT NULL,
                content_hash TEXT NULL,
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                attempt INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                slot TEXT NOT NULL DEFAULT '',
                PRIMARY KEY (project_id, artifact_id, version),
                UNIQUE (run_id, step_id, attempt, slot)
            );
            INSERT INTO project_artifacts_legacy (
                project_id, artifact_id, version, artifact_type, status,
                content_hash, run_id, step_id, attempt, created_at, slot)
            SELECT project_id, artifact_id, version, artifact_type, status,
                content_hash, run_id, step_id, attempt, created_at, slot
            FROM project_artifacts;
            DROP TABLE project_artifacts;
            ALTER TABLE project_artifacts_legacy RENAME TO project_artifacts;
            """;
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string database)
    {
        var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        return connection;
    }

    private static int UniqueIndexCount(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA index_list({table});";
        using var reader = command.ExecuteReader();
        var count = 0;
        while (reader.Read())
        {
            if (reader.GetInt32(2) == 1)
            {
                count++;
            }
        }

        return count;
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"cronusflow-artifact-producer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
