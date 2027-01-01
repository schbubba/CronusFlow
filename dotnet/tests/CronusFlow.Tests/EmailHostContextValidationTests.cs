using System.Security.Cryptography;
using System.Text;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.Uploads;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Email;
using CronusFlow.Operations;

namespace CronusFlow.Tests;

public sealed class EmailHostContextValidationTests
{
    [Fact]
    public async Task Attachment_source_reads_project_artifact_and_rejects_other_organizations()
    {
        using var temp = new TempDirectory();
        var runsPath = Path.Combine(temp.Path, "runs.db");
        var projects = new ProjectStore(runsPath);
        var project = projects.CreateInOrganization(
            "Email context project",
            null,
            null,
            "user_owner",
            "org_a");
        var store = new WorkflowRunStore(runsPath);
        var uploads = new ProjectUploadStore(runsPath);
        var bytes = Encoding.UTF8.GetBytes("attachment body");
        var relativePath = $"projects/{project.ProjectId}/uploads/notes.txt";
        var fullPath = Path.Combine(temp.Path, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllBytesAsync(fullPath, bytes);
        uploads.Add(new ProjectUploadRecord(
            project.ProjectId,
            "upload_notes",
            "notes.txt",
            "text/plain",
            bytes.Length,
            relativePath,
            DateTimeOffset.Parse("2026-12-28T10:00:00Z")));

        var source = new EmailArtifactAttachmentContentSource(
            new ArtifactApi(store, projects, uploads),
            projects);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var attachment = new EmailDraftAttachment(
            project.ProjectId,
            "upload_notes",
            1,
            "notes.txt",
            "text/plain",
            bytes.Length,
            sha);

        var resolved = await source.ResolveAsync(
            "org_a",
            project.ProjectId,
            attachment,
            CancellationToken.None);
        Assert.NotNull(resolved);
        Assert.Equal(bytes, resolved.Bytes);
        Assert.Equal(sha, resolved.Sha256);

        Assert.Null(await source.ResolveAsync(
            "org_other",
            project.ProjectId,
            attachment,
            CancellationToken.None));
        Assert.Null(await source.ResolveAsync(
            "org_a",
            project.ProjectId,
            attachment with { MediaType = "application/pdf" },
            CancellationToken.None));
        Assert.Null(await source.ResolveAsync(
            "org_a",
            project.ProjectId,
            attachment with { Version = 2 },
            CancellationToken.None));
    }

    [Fact]
    public async Task Link_validator_checks_project_scope_and_owner_records()
    {
        using var temp = new TempDirectory();
        var runsPath = Path.Combine(temp.Path, "runs.db");
        var projects = new ProjectStore(runsPath);
        var project = projects.CreateInOrganization(
            "Email links project",
            null,
            null,
            "user_owner",
            "org_a");
        var runs = new WorkflowRunStore(runsPath);
        var operations = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var validator = new EmailHostLinkValidator(projects, runs, operations);

        Assert.True(await validator.ValidateAsync(
            "org_a",
            project.ProjectId,
            null,
            null,
            null,
            null,
            CancellationToken.None));
        Assert.False(await validator.ValidateAsync(
            "org_other",
            project.ProjectId,
            null,
            null,
            null,
            null,
            CancellationToken.None));
        Assert.False(await validator.ValidateAsync(
            "org_a",
            project.ProjectId,
            "run_missing",
            null,
            null,
            null,
            CancellationToken.None));
        Assert.False(await validator.ValidateAsync(
            "org_a",
            project.ProjectId,
            null,
            "step_without_run",
            null,
            null,
            CancellationToken.None));
        Assert.False(await validator.ValidateAsync(
            "org_a",
            project.ProjectId,
            null,
            null,
            "op_missing",
            null,
            CancellationToken.None));
        Assert.False(await validator.ValidateAsync(
            "org_a",
            project.ProjectId,
            null,
            null,
            null,
            "wi_missing",
            CancellationToken.None));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-email-context-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Temporary cleanup is best effort.
            }
        }
    }
}
