namespace CronusFlow.Organization;

public static class OrganizationTemplateVisibilities
{
    public const string Private = "private";
    public const string Platform = "platform";
    public const string SharedFuture = "shared_future";

    public static readonly IReadOnlyList<string> All =
        [Private, Platform, SharedFuture];

    public static bool IsValid(string? value) =>
        value is Private or Platform or SharedFuture;
}

public static class OrganizationTemplateStatuses
{
    public const string Active = "active";
    public const string Deprecated = "deprecated";

    public static readonly IReadOnlyList<string> All = [Active, Deprecated];

    public static bool IsValid(string? value) => value is Active or Deprecated;
}

public static class OrganizationTemplateVersionStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Deprecated = "deprecated";

    public static readonly IReadOnlyList<string> All =
        [Draft, Published, Deprecated];

    public static bool IsValid(string? value) =>
        value is Draft or Published or Deprecated;
}

public static class OrganizationTemplateAdoptionStatuses
{
    public const string Active = "active";
    public const string Superseded = "superseded";
    public const string Withdrawn = "withdrawn";

    public static readonly IReadOnlyList<string> All =
        [Active, Superseded, Withdrawn];

    public static bool IsValid(string? value) =>
        value is Active or Superseded or Withdrawn;
}

public static class OrganizationTemplateInstantiationModes
{
    public const string Initial = "initial";
    public const string UpdateProposal = "update_proposal";

    public static readonly IReadOnlyList<string> All = [Initial, UpdateProposal];

    public static bool IsValid(string? value) =>
        value is Initial or UpdateProposal;
}

public static class OrganizationTemplateInstantiationStatuses
{
    public const string Previewed = "previewed";
    public const string Applied = "applied";
    public const string Failed = "failed";
    public const string Rejected = "rejected";

    public static readonly IReadOnlyList<string> All =
        [Previewed, Applied, Failed, Rejected];

    public static bool IsValid(string? value) =>
        value is Previewed or Applied or Failed or Rejected;
}

public static class OrganizationTemplateProposalStatuses
{
    public const string Draft = "draft";
    public const string Previewed = "previewed";
    public const string Approved = "approved";
    public const string Applied = "applied";
    public const string Rejected = "rejected";
    public const string Stale = "stale";

    public static readonly IReadOnlyList<string> All =
        [Draft, Previewed, Approved, Applied, Rejected, Stale];

    public static bool IsValid(string? value) =>
        value is Draft or Previewed or Approved or Applied or Rejected or Stale;
}

public static class OrganizationTemplateLimits
{
    public const int MaxIdLength = 128;
    public const int MaxElementKeyLength = 64;
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 2000;
    public const int MaxTextLength = 1000;
    public const int MaxChangelogLength = 2000;
    public const int MaxScheduleLength = 100;
    public const int MaxContentHashLength = 64;
    public const int MaxDiffSummaryLength = 20000;
}

public static class OrganizationTemplateErrorCodes
{
    public const string ValidationFailed = "organization.template.validation_failed";
    public const string NotFound = "organization.template.not_found";
    public const string AlreadyExists = "organization.template.already_exists";
    public const string VersionImmutable = "organization.template.version_immutable";
    public const string VersionNotDraft = "organization.template.version_not_draft";
    public const string VersionNotPublished =
        "organization.template.version_not_published";
    public const string DuplicateAdoption = "organization.template.adoption_duplicate";
    public const string InstantiationConflict =
        "organization.template.instantiation_conflict";
    public const string ProposalInvalid = "organization.template.proposal_invalid";
    public const string ProposalStale = "organization.template.proposal_stale";
}

public static class OrganizationTemplateEventTypes
{
    public const string TemplateCreated = "organization.template.created";
    public const string TemplateDeprecated = "organization.template.deprecated";
    public const string VersionCreated = "organization.template.version_created";
    public const string VersionPublished = "organization.template.version_published";
    public const string VersionDeleted = "organization.template.version_deleted";
    public const string InstantiationPreviewed =
        "organization.template.instantiation_previewed";
    public const string InstantiationApplied =
        "organization.template.instantiation_applied";
    public const string InstantiationFailed =
        "organization.template.instantiation_failed";
    public const string AdoptionCreated = "organization.template.adoption_created";
    public const string AdoptionWithdrawn = "organization.template.adoption_withdrawn";
    public const string ProposalCreated = "organization.template.proposal_created";
    public const string ProposalPreviewed = "organization.template.proposal_previewed";
    public const string ProposalApproved = "organization.template.proposal_approved";
    public const string ProposalApplied = "organization.template.proposal_applied";
    public const string ProposalStale = "organization.template.proposal_stale";
}
