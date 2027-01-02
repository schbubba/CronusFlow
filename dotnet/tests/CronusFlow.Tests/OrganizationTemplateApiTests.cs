using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Security;
using CronusFlow.App.Web;

namespace CronusFlow.Tests;

public sealed class OrganizationTemplateApiTests
{
    [Fact]
    public async Task Template_lifecycle_instantiation_adoption_proposal_export_import_and_scope()
    {
        using var temp = new ApiTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var csrf = await LoginAsync(owner, "owner", "correct horse battery");
        var alpha = await CreateOrganizationAsync(owner, csrf, "Template Alpha");
        var beta = await CreateOrganizationAsync(owner, csrf, "Template Beta");

        var templateId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/templates",
            new
            {
                key = "ops",
                name = "Operations template",
                description = "Starter operations structure",
                visibility = "private",
            },
            HttpStatusCode.Created,
            "templateId");

        var versionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/templates/{templateId}/versions",
            new { changelog = "Initial draft" },
            HttpStatusCode.Created,
            "templateVersionId");

        var content = new
        {
            units = new object[]
            {
                new
                {
                    elementKey = "ops",
                    parentElementKey = (string?)null,
                    name = "Operations",
                    unitType = "department",
                    sortOrder = 0,
                    isRequired = true,
                },
            },
            jobs = new object[]
            {
                new
                {
                    elementKey = "engineer",
                    title = "Engineer",
                    level = "Senior",
                    summary = "Builds systems",
                    qualifications = (string?)null,
                    duties = new object[]
                    {
                        new { sortOrder = 0, description = "Build and run systems" },
                    },
                },
            },
            positions = new object[]
            {
                new
                {
                    elementKey = "eng-1",
                    unitElementKey = "ops",
                    jobElementKey = "engineer",
                    titleOverride = "Lead Engineer",
                    headcount = 1,
                    reportsToElementKey = (string?)null,
                    isRequired = true,
                },
                new
                {
                    elementKey = "eng-intern",
                    unitElementKey = "ops",
                    jobElementKey = "engineer",
                    titleOverride = "Intern",
                    headcount = 1,
                    reportsToElementKey = "eng-1",
                    isRequired = false,
                },
            },
            roles = Array.Empty<object>(),
            responsibilities = new object[]
            {
                new
                {
                    elementKey = "resp_ops",
                    title = "Operate systems",
                    description = (string?)null,
                    category = "operational",
                },
            },
            unitResponsibilities = Array.Empty<object>(),
            positionResponsibilities = new object[]
            {
                new { positionElementKey = "eng-1", responsibilityElementKey = "resp_ops" },
            },
            roleResponsibilities = Array.Empty<object>(),
            workforceRequirements = Array.Empty<object>(),
            policyAssociations = Array.Empty<object>(),
            workflowAssociations = Array.Empty<object>(),
            scheduleExpectations = Array.Empty<object>(),
        };

        using (var update = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/templates/{templateId}/versions/{versionId}/content",
                   content,
                   csrf))
        {
            var payload = await update.Content.ReadAsStringAsync();
            Assert.True(update.StatusCode == HttpStatusCode.OK, payload);
        }

        using (var readContent = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/templates/{templateId}/versions/{versionId}/content")))
        {
            Assert.Equal(
                1,
                readContent.RootElement
                    .GetProperty("content")
                    .GetProperty("units")
                    .GetArrayLength());
        }

        string contentHash;
        using (var publish = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates/{templateId}/versions/{versionId}/publish",
                   null,
                   csrf))
        {
            var payload = await publish.Content.ReadAsStringAsync();
            Assert.True(publish.StatusCode == HttpStatusCode.OK, payload);
            using var json = JsonDocument.Parse(payload);
            Assert.Equal("published", json.RootElement.GetProperty("status").GetString());
            contentHash = json.RootElement.GetProperty("contentHash").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(contentHash));
        }

        // Export the pinned version and import it into another organization.
        string exportedBody;
        using (var export = await owner.GetAsync(
                   $"/api/organizations/{alpha}/templates/{templateId}/versions/{versionId}/export"))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            exportedBody = await export.Content.ReadAsStringAsync();
        }

        using (var exported = JsonDocument.Parse(exportedBody))
        {
            var document = exported.RootElement;
            Assert.Equal("organization-template/v1", document.GetProperty("formatVersion").GetString());
            Assert.Equal(contentHash, document.GetProperty("contentHash").GetString());
            using (var platformImport = await SendAsync(
                       owner,
                       HttpMethod.Post,
                       $"/api/organizations/{beta}/templates/import",
                       new
                       {
                           templateId = "tpl_import_platform",
                           key = document.GetProperty("key").GetString(),
                           name = "Platform import attempt",
                           description = document.GetProperty("description").GetString(),
                           visibility = "platform",
                           versionNo = document.GetProperty("versionNo").GetInt32(),
                           changelog = document.GetProperty("changelog").GetString(),
                           contentHash = document.GetProperty("contentHash").GetString(),
                           content = document.GetProperty("content"),
                       },
                       csrf))
            {
                var platformPayload = await platformImport.Content.ReadAsStringAsync();
                Assert.True(platformImport.StatusCode == HttpStatusCode.BadRequest, platformPayload);
            }

            using var import = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{beta}/templates/import",
                new
                {
                    templateId = "tpl_import_beta",
                    key = document.GetProperty("key").GetString(),
                    name = "Imported operations template",
                    description = document.GetProperty("description").GetString(),
                    visibility = "private",
                    versionNo = document.GetProperty("versionNo").GetInt32(),
                    changelog = document.GetProperty("changelog").GetString(),
                    contentHash = document.GetProperty("contentHash").GetString(),
                    content = document.GetProperty("content"),
                },
                csrf);
            var payload = await import.Content.ReadAsStringAsync();
            Assert.True(import.StatusCode == HttpStatusCode.Created, payload);
            using var imported = JsonDocument.Parse(payload);
            Assert.Equal(contentHash, imported.RootElement.GetProperty("contentHash").GetString());
            Assert.Equal("published", imported.RootElement.GetProperty("status").GetString());
        }

        // Invalid content is rejected with field-level errors and stays draft.
        var invalidTemplateId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/templates",
            new { key = "invalid", name = "Invalid template" },
            HttpStatusCode.Created,
            "templateId");
        var invalidVersionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/templates/{invalidTemplateId}/versions",
            new { changelog = "Invalid" },
            HttpStatusCode.Created,
            "templateVersionId");
        using (var invalidUpdate = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/templates/{invalidTemplateId}/versions/{invalidVersionId}/content",
                   new
                   {
                       units = Array.Empty<object>(),
                       jobs = Array.Empty<object>(),
                       positions = Array.Empty<object>(),
                       roles = new object[]
                       {
                           new
                           {
                               elementKey = "auditor",
                               name = "Auditor",
                               scopeKind = "organization",
                               description = (string?)null,
                               authorities = new object[]
                               {
                                   new
                                   {
                                       authorityCode = "missing.authority",
                                       constraintJson = (string?)null,
                                   },
                               },
                           },
                       },
                       responsibilities = Array.Empty<object>(),
                       unitResponsibilities = Array.Empty<object>(),
                       positionResponsibilities = Array.Empty<object>(),
                       roleResponsibilities = Array.Empty<object>(),
                       workforceRequirements = Array.Empty<object>(),
                       policyAssociations = Array.Empty<object>(),
                       workflowAssociations = Array.Empty<object>(),
                       scheduleExpectations = Array.Empty<object>(),
                   },
                   csrf))
        {
            var invalidUpdatePayload = await invalidUpdate.Content.ReadAsStringAsync();
            Assert.True(
                invalidUpdate.StatusCode == HttpStatusCode.OK,
                invalidUpdatePayload);
        }

        using (var rejected = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates/{invalidTemplateId}/versions/{invalidVersionId}/publish",
                   null,
                   csrf))
        {
            var payload = await rejected.Content.ReadAsStringAsync();
            Assert.True(
                rejected.StatusCode == HttpStatusCode.BadRequest,
                payload);
            using var json = JsonDocument.Parse(payload);
            var errors = json.RootElement.GetProperty("errors").EnumerateArray().ToArray();
            Assert.Contains(errors, item =>
                item.GetProperty("field").GetString() == "roles.authorities.authorityCode");
        }

        // Adopt the published version.
        var adoptionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/template-adoptions",
            new { templateVersionId = versionId },
            HttpStatusCode.Created,
            "adoptionId");

        // Preview and apply instantiation creates real rows with provenance.
        using (var preview = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates/{templateId}/instantiate/preview",
                   new
                   {
                       templateVersionId = versionId,
                       adoptionId,
                       mode = "initial",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            var payload = await preview.Content.ReadAsStringAsync();
            Assert.True(preview.StatusCode == HttpStatusCode.OK, payload);
            using var json = JsonDocument.Parse(payload);
            Assert.True(json.RootElement.GetProperty("canApply").GetBoolean());
            var planned = json.RootElement.GetProperty("planned").EnumerateArray().ToArray();
            Assert.Contains(planned, item =>
                item.GetProperty("kind").GetString() == "unit"
                && item.GetProperty("elementKey").GetString() == "ops");
            Assert.Contains(planned, item =>
                item.GetProperty("kind").GetString() == "job_definition");
            Assert.Contains(planned, item =>
                item.GetProperty("kind").GetString() == "position"
                && item.GetProperty("elementKey").GetString() == "eng-1");
        }

        using (var apply = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates/{templateId}/instantiate/apply",
                   new
                   {
                       templateVersionId = versionId,
                       adoptionId,
                       mode = "initial",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            var payload = await apply.Content.ReadAsStringAsync();
            Assert.True(apply.StatusCode == HttpStatusCode.OK, payload);
            using var json = JsonDocument.Parse(payload);
            var created = json.RootElement.GetProperty("created").EnumerateArray().ToArray();
            Assert.Contains(created, item =>
                item.GetProperty("kind").GetString() == "unit");
            Assert.Contains(created, item =>
                item.GetProperty("kind").GetString() == "position");
        }

        // Simulate rows created before the workforce provenance migration.
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(temp.Path, "workforce.db"),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE job_definitions
                SET source_template_version_id = NULL, source_template_element_key = NULL
                WHERE code = 'engineer';
                UPDATE job_definition_versions
                SET source_template_version_id = NULL, source_template_element_key = NULL;
                """;
            command.ExecuteNonQuery();
        }

        using (var units = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/units")))
        {
            var items = units.RootElement.GetProperty("units").EnumerateArray().ToArray();
            Assert.Contains(items, item =>
                item.GetProperty("code").GetString() == "ops");
        }
        string initialEng1PositionId;
        using (var positions = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions")))
        {
            var items = positions.RootElement.GetProperty("positions").EnumerateArray().ToArray();
            var eng1 = items.Single(item => item.GetProperty("code").GetString() == "eng-1");
            initialEng1PositionId = eng1.GetProperty("positionId").GetString()!;
            Assert.Equal(versionId, eng1.GetProperty("sourceTemplateVersionId").GetString());
            Assert.Equal("eng-1", eng1.GetProperty("sourceTemplateElementKey").GetString());
            Assert.Contains(items, item =>
                item.GetProperty("code").GetString() == "eng-intern");
        }
        using (var jobs = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/job-definitions")))
        {
            Assert.Contains(
                jobs.RootElement.GetProperty("jobDefinitions").EnumerateArray(),
                item => item.GetProperty("code").GetString() == "engineer");
        }
        using (var members = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/members")))
        {
            Assert.Empty(members.RootElement.GetProperty("members").EnumerateArray());
        }
        using (var agents = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/agents")))
        {
            Assert.Empty(agents.RootElement.GetProperty("agents").EnumerateArray());
        }

        // A rerun preview reports conflicts and apply is rejected.
        using (var rerunPreview = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates/{templateId}/instantiate/preview",
                   new
                   {
                       templateVersionId = versionId,
                       mode = "initial",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            var payload = await rerunPreview.Content.ReadAsStringAsync();
            Assert.True(rerunPreview.StatusCode == HttpStatusCode.OK, payload);
            using var json = JsonDocument.Parse(payload);
            Assert.False(json.RootElement.GetProperty("canApply").GetBoolean());
            Assert.NotEmpty(json.RootElement.GetProperty("conflicts").EnumerateArray());
        }
        using (var rerunApply = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates/{templateId}/instantiate/apply",
                   new
                   {
                       templateVersionId = versionId,
                       mode = "initial",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, rerunApply.StatusCode);
        }

        // Publishing a new version changes zero organization rows.
        var nextDraftId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/templates/{templateId}/versions/{versionId}/draft",
            new { changelog = "Second version" },
            HttpStatusCode.Created,
            "templateVersionId");
        int unitCountBeforeNewVersion;
        using (var beforePublish = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/units")))
        {
            unitCountBeforeNewVersion = beforePublish.RootElement
                .GetProperty("units")
                .GetArrayLength();
        }
        using (var nextContentUpdate = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/templates/{templateId}/versions/{nextDraftId}/content",
                   new
                   {
                       units = new object[]
                       {
                           new
                           {
                               elementKey = "ops",
                               parentElementKey = (string?)null,
                               name = "Operations",
                               unitType = "department",
                               sortOrder = 0,
                               isRequired = true,
                           },
                           new
                           {
                               elementKey = "support",
                               parentElementKey = "ops",
                               name = "Support",
                               unitType = "team",
                               sortOrder = 1,
                               isRequired = true,
                           },
                       },
                       jobs = new object[]
                       {
                           new
                           {
                               elementKey = "engineer",
                               title = "Engineer Updated",
                               level = "Staff",
                               summary = "Builds systems",
                               qualifications = (string?)null,
                               duties = new object[]
                               {
                                   new { sortOrder = 0, description = "Build and run systems" },
                                   new { sortOrder = 1, description = "Mentor engineers" },
                               },
                           },
                       },
                       positions = new object[]
                       {
                           new
                           {
                               elementKey = "eng-1",
                               unitElementKey = "ops",
                               jobElementKey = "engineer",
                               titleOverride = "Senior Engineer",
                               headcount = 2,
                               reportsToElementKey = (string?)null,
                               isRequired = true,
                           },
                           new
                           {
                               elementKey = "eng-intern",
                               unitElementKey = "ops",
                               jobElementKey = "engineer",
                               titleOverride = "Intern",
                               headcount = 1,
                               reportsToElementKey = "eng-1",
                               isRequired = false,
                           },
                           new
                           {
                               elementKey = "eng-2",
                               unitElementKey = "ops",
                               jobElementKey = "engineer",
                               titleOverride = "Engineer II",
                               headcount = 1,
                               reportsToElementKey = "eng-1",
                               isRequired = false,
                           },
                       },
                       roles = Array.Empty<object>(),
                       responsibilities = new object[]
                       {
                           new
                           {
                               elementKey = "resp_ops",
                               title = "Operate systems",
                               description = (string?)null,
                               category = "operational",
                           },
                       },
                       unitResponsibilities = new object[]
                       {
                           new { unitElementKey = "ops", responsibilityElementKey = "resp_ops" },
                       },
                       positionResponsibilities = new object[]
                       {
                           new { positionElementKey = "eng-1", responsibilityElementKey = "resp_ops" },
                           new { positionElementKey = "eng-2", responsibilityElementKey = "resp_ops" },
                       },
                       roleResponsibilities = Array.Empty<object>(),
                       workforceRequirements = Array.Empty<object>(),
                       policyAssociations = Array.Empty<object>(),
                       workflowAssociations = Array.Empty<object>(),
                       scheduleExpectations = Array.Empty<object>(),
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, nextContentUpdate.StatusCode);
        }
        using (var nextPublish = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates/{templateId}/versions/{nextDraftId}/publish",
                   null,
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, nextPublish.StatusCode);
        }
        using (var afterPublish = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/units")))
        {
            Assert.Equal(
                unitCountBeforeNewVersion,
                afterPublish.RootElement.GetProperty("units").GetArrayLength());
        }

        var proposalId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/template-update-proposals",
            new { adoptionId, toVersionId = nextDraftId },
            HttpStatusCode.Created,
            "proposalId");
        int previewRowVersion;
        using (var proposalPreview = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/template-update-proposals/{proposalId}/preview",
                   null,
                   csrf))
        {
            var payload = await proposalPreview.Content.ReadAsStringAsync();
            Assert.True(proposalPreview.StatusCode == HttpStatusCode.OK, payload);
            using var json = JsonDocument.Parse(payload);
            var diff = json.RootElement.GetProperty("diff").EnumerateArray().ToArray();
            Assert.Contains(diff, item =>
                item.GetProperty("elementKey").GetString() == "support");
            previewRowVersion = json.RootElement
                .GetProperty("proposal")
                .GetProperty("rowVersion")
                .GetInt32();
        }

        int approvedRowVersion;
        using (var approve = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/template-update-proposals/{proposalId}/approve",
                   new { expectedRowVersion = previewRowVersion },
                   csrf))
        {
            var payload = await approve.Content.ReadAsStringAsync();
            Assert.True(approve.StatusCode == HttpStatusCode.OK, payload);
            using var json = JsonDocument.Parse(payload);
            Assert.Equal("approved", json.RootElement.GetProperty("status").GetString());
            approvedRowVersion = json.RootElement.GetProperty("rowVersion").GetInt32();
        }
        using (var applyProposal = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/template-update-proposals/{proposalId}/apply",
                   new { expectedRowVersion = approvedRowVersion },
                   csrf))
        {
            var payload = await applyProposal.Content.ReadAsStringAsync();
            Assert.True(applyProposal.StatusCode == HttpStatusCode.OK, payload);
        }
        using (var afterApply = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/units")))
        {
            Assert.Contains(
                afterApply.RootElement.GetProperty("units").EnumerateArray(),
                item => item.GetProperty("code").GetString() == "support");
        }
        string updatedEng1PositionId;
        string updatedInternPositionId;
        using (var updatedPositions = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/workforce/positions")))
        {
            var items = updatedPositions.RootElement.GetProperty("positions").EnumerateArray().ToArray();
            var eng1 = items.Single(item => item.GetProperty("code").GetString() == "eng-1");
            updatedEng1PositionId = eng1.GetProperty("positionId").GetString()!;
            Assert.Equal("Senior Engineer", eng1.GetProperty("titleOverride").GetString());
            Assert.Equal(2, eng1.GetProperty("headcount").GetInt32());
            Assert.Equal(nextDraftId, eng1.GetProperty("sourceTemplateVersionId").GetString());
            Assert.Equal("eng-1", eng1.GetProperty("sourceTemplateElementKey").GetString());
            Assert.Contains(items, item =>
                item.GetProperty("code").GetString() == "eng-2"
                && item.GetProperty("sourceTemplateVersionId").GetString() == nextDraftId
                && item.GetProperty("sourceTemplateElementKey").GetString() == "eng-2");
            updatedInternPositionId = items
                .Single(item => item.GetProperty("code").GetString() == "eng-intern")
                .GetProperty("positionId")
                .GetString()!;
            Assert.NotEqual(initialEng1PositionId, updatedEng1PositionId);
        }
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(temp.Path, "workforce.db"),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using (var staleReporting = connection.CreateCommand())
            {
                staleReporting.CommandText = """
                    SELECT COUNT(*) FROM position_reporting_relationships
                    WHERE effective_to IS NULL
                      AND (position_id = $old OR reports_to_position_id = $old);
                    """;
                staleReporting.Parameters.AddWithValue("$old", initialEng1PositionId);
                Assert.Equal(0L, Convert.ToInt64(staleReporting.ExecuteScalar()));
            }
            using (var currentReporting = connection.CreateCommand())
            {
                currentReporting.CommandText = """
                    SELECT reports_to_position_id FROM position_reporting_relationships
                    WHERE position_id = $intern AND effective_to IS NULL;
                    """;
                currentReporting.Parameters.AddWithValue("$intern", updatedInternPositionId);
                Assert.Equal(
                    updatedEng1PositionId,
                    currentReporting.ExecuteScalar() as string);
            }
        }
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(temp.Path, "organization.db"),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using (var oldAssignments = connection.CreateCommand())
            {
                oldAssignments.CommandText = """
                    SELECT COUNT(*) FROM responsibility_assignments
                    WHERE position_id = $old AND status = 'active';
                    """;
                oldAssignments.Parameters.AddWithValue("$old", initialEng1PositionId);
                Assert.Equal(0L, Convert.ToInt64(oldAssignments.ExecuteScalar()));
            }
            using (var newAssignments = connection.CreateCommand())
            {
                newAssignments.CommandText = """
                    SELECT COUNT(*) FROM responsibility_assignments
                    WHERE position_id = $new AND status = 'active';
                    """;
                newAssignments.Parameters.AddWithValue("$new", updatedEng1PositionId);
                Assert.Equal(1L, Convert.ToInt64(newAssignments.ExecuteScalar()));
            }
        }
        string engineerDefinitionId;
        using (var updatedJobs = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/workforce/job-definitions")))
        {
            engineerDefinitionId = updatedJobs.RootElement
                .GetProperty("jobDefinitions")
                .EnumerateArray()
                .Single(item => item.GetProperty("code").GetString() == "engineer")
                .GetProperty("jobDefinitionId")
                .GetString()!;
        }
        using (var jobVersions = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/job-definitions/{engineerDefinitionId}/versions")))
        {
            Assert.Contains(
                jobVersions.RootElement.GetProperty("versions").EnumerateArray(),
                item => item.GetProperty("versionNo").GetInt32() >= 2
                    && item.GetProperty("title").GetString() == "Engineer Updated");
        }

        using (var audit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/audit/events?eventType=organization.template.version_published&limit=200")))
        {
            Assert.NotEmpty(audit.RootElement.GetProperty("items").EnumerateArray());
        }

        // Viewer reads templates, cannot manage them, and private templates are not platform reads.
        await CreateUserAsync(owner, csrf, alpha, "template-viewer", "viewer");
        using var viewer = Client(server);
        var viewerCsrf = await LoginAsync(
            viewer,
            "template-viewer",
            "member-pass-12345");
        using (var setActive = await SendAsync(
                   viewer,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = alpha },
                   viewerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, setActive.StatusCode);
        }
        using (var viewerRead = await viewer.GetAsync(
                   $"/api/organizations/{alpha}/templates"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerRead.StatusCode);
        }
        using (var viewerCreate = await SendAsync(
                   viewer,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/templates",
                   new { key = "viewer", name = "Viewer attempt" },
                   viewerCsrf))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerCreate.StatusCode);
        }
        using (var platformList = await viewer.GetAsync("/api/templates"))
        {
            Assert.Equal(HttpStatusCode.OK, platformList.StatusCode);
            using var list = JsonDocument.Parse(
                await platformList.Content.ReadAsStringAsync());
            Assert.Empty(list.RootElement.GetProperty("templates").EnumerateArray());
        }
        using (var platformPrivate = await viewer.GetAsync($"/api/templates/{templateId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, platformPrivate.StatusCode);
        }
        using (var betaViewerRead = await viewer.GetAsync(
                   $"/api/organizations/{beta}/templates"))
        {
            Assert.Equal(HttpStatusCode.NotFound, betaViewerRead.StatusCode);
        }
    }

    [Fact]
    public void OpenApi_documents_template_routes_and_safe_schemas()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var expected in new[]
                 {
                     "/api/organizations/{organizationId}/templates",
                     "/api/organizations/{organizationId}/templates/import",
                     "/api/organizations/{organizationId}/templates/{templateId}/versions",
                     "/api/organizations/{organizationId}/templates/{templateId}/versions/{templateVersionId}/content",
                     "/api/organizations/{organizationId}/templates/{templateId}/versions/{templateVersionId}/publish",
                     "/api/organizations/{organizationId}/templates/{templateId}/versions/{templateVersionId}/export",
                     "/api/organizations/{organizationId}/templates/{templateId}/instantiate/preview",
                     "/api/organizations/{organizationId}/templates/{templateId}/instantiate/apply",
                     "/api/organizations/{organizationId}/template-adoptions",
                     "/api/organizations/{organizationId}/template-update-proposals",
                     "/api/organizations/{organizationId}/template-update-proposals/{proposalId}/preview",
                     "/api/templates",
                     "/api/templates/{templateId}",
                 })
        {
            Assert.True(paths.TryGetProperty(expected, out _), expected);
        }

        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        foreach (var name in new[]
                 {
                     "OrganizationTemplate",
                     "OrganizationTemplateVersion",
                     "OrganizationTemplateAdoption",
                     "OrganizationTemplateContent",
                     "OrganizationTemplateExportDocument",
                     "TemplateUpdateProposal",
                     "OrganizationTemplateAdoptionCreateRequest",
                     "OrganizationTemplateInstantiateRequest",
                 })
        {
            var properties = schemas.GetProperty(name).GetProperty("properties");
            foreach (var property in properties.EnumerateObject())
            {
                Assert.DoesNotContain("password", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("token", property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Template_routes_map_to_fail_closed_permissions()
    {
        var org = "/api/organizations/{organizationId}";
        var readRoutes = new[]
        {
            org + "/templates",
            org + "/templates/{templateId}",
            org + "/templates/{templateId}/versions",
            org + "/templates/{templateId}/versions/{templateVersionId}",
            org + "/templates/{templateId}/versions/{templateVersionId}/content",
            org + "/templates/{templateId}/versions/{templateVersionId}/export",
            org + "/template-adoptions",
            org + "/template-update-proposals",
            org + "/template-update-proposals/{proposalId}",
        };
        foreach (var route in readRoutes)
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement("GET", route, out var requirement), route);
            Assert.Equal(RbacPermissions.OrganizationTemplateRead, requirement.Permission);
            Assert.False(requirement.HumanOnly, route);
            Assert.Equal(RbacScopeKind.Organization, requirement.Kind);
        }

        var manageRoutes = new (string Method, string Route)[]
        {
            ("POST", org + "/templates"),
            ("PATCH", org + "/templates/{templateId}"),
            ("POST", org + "/templates/import"),
            ("POST", org + "/templates/{templateId}/versions"),
            ("DELETE", org + "/templates/{templateId}/versions/{templateVersionId}"),
            ("PUT", org + "/templates/{templateId}/versions/{templateVersionId}/content"),
            ("POST", org + "/templates/{templateId}/versions/{templateVersionId}/draft"),
            ("POST", org + "/templates/{templateId}/versions/{templateVersionId}/publish"),
            ("POST", org + "/templates/{templateId}/instantiate/preview"),
            ("POST", org + "/templates/{templateId}/instantiate/apply"),
            ("POST", org + "/template-adoptions"),
            ("POST", org + "/template-adoptions/{adoptionId}/withdraw"),
            ("POST", org + "/template-update-proposals"),
            ("POST", org + "/template-update-proposals/{proposalId}/preview"),
            ("POST", org + "/template-update-proposals/{proposalId}/approve"),
            ("POST", org + "/template-update-proposals/{proposalId}/apply"),
        };
        foreach (var (method, route) in manageRoutes)
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement(method, route, out var requirement), route);
            Assert.Equal(RbacPermissions.OrganizationTemplateManage, requirement.Permission);
            Assert.True(requirement.HumanOnly, route);
        }

        foreach (var route in new[]
                 {
                     "/api/templates",
                     "/api/templates/{templateId}",
                     "/api/templates/{templateId}/versions",
                     "/api/templates/{templateId}/versions/{templateVersionId}",
                     "/api/templates/{templateId}/versions/{templateVersionId}/content",
                     "/api/templates/{templateId}/versions/{templateVersionId}/export",
                 })
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement("GET", route, out var requirement), route);
            Assert.Equal(RbacPermissions.OrganizationTemplateRead, requirement.Permission);
            Assert.Equal(RbacScopeKind.AnyOrganization, requirement.Kind);
            Assert.False(requirement.HumanOnly, route);
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "openapi.app.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private static async Task CreateUserAsync(
        HttpClient owner,
        string csrf,
        string organizationId,
        string loginName,
        string role)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/users",
            new
            {
                displayName = loginName,
                loginName,
                password = "member-pass-12345",
                roles = new[] { role },
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<string> CreateJsonAsync(
        HttpClient client,
        string csrf,
        HttpMethod method,
        string path,
        object body,
        HttpStatusCode expected,
        string propertyName)
    {
        using var response = await SendAsync(client, method, path, body, csrf);
        var payload = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == expected,
            $"{method} {path}: expected {(int)expected}, got {(int)response.StatusCode}: {payload}");
        using var json = JsonDocument.Parse(payload);
        return json.RootElement.GetProperty(propertyName).GetString()!;
    }

    private static async Task<string> CreateOrganizationAsync(
        HttpClient owner,
        string csrf,
        string name)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("organizationId").GetString()!;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request);
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await StartAsync(data);
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<string> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookies = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .Select(value => value.TrimStart())
            .ToArray();
        var csrf = cookies.First(value => value.StartsWith(
            $"{SecurityService.CsrfCookie}=",
            StringComparison.Ordinal));
        var pair = csrf.Split(';')[0];
        return pair[(pair.IndexOf('=') + 1)..];
    }

    private sealed class ApiTempDirectory : IDisposable
    {
        public ApiTempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-template-api-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
