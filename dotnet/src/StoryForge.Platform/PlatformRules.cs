using System.Text.RegularExpressions;

namespace StoryForge.Platform;

public static class PlatformRules
{
    private static readonly Regex IdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SlugPattern = new(
        "^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex RegionPattern = new(
        "^[a-z0-9][a-z0-9-]{1,31}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Sha256Pattern = new(
        "^[0-9a-fA-F]{64}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ObjectKeySegmentPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ErrorCodePattern = new(
        "^[a-z0-9][a-z0-9_.:-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    public static string RequireId(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > PlatformLimits.MaxIdLength
            || !IdPattern.IsMatch(value))
        {
            throw new PlatformValidationException($"{name} must be a bounded safe identifier.");
        }

        return value;
    }

    public static string RequireSlug(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length is < 3 or > 63
            || !SlugPattern.IsMatch(value))
        {
            throw new PlatformValidationException("Account slug must be 3 to 63 lower-case letters, digits or hyphens and must not start or end with a hyphen.");
        }

        return value;
    }

    public static string RequireRegion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 32
            || !RegionPattern.IsMatch(value))
        {
            throw new PlatformValidationException("Data region must be a bounded lower-case identifier.");
        }

        return value;
    }

    public static string RequireText(string? value, string name, int maxLength, bool allowOptional = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (allowOptional)
            {
                return string.Empty;
            }

            throw new PlatformValidationException($"{name} is required.");
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength || trimmed.Any(char.IsControl))
        {
            throw new PlatformValidationException($"{name} must be at most {maxLength} characters and contain no control characters.");
        }

        return trimmed;
    }

    public static string? OptionalText(string? value, string name, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireText(value, name, maxLength);
    }

    public static string RequireEmail(string? value)
    {
        var email = RequireText(value, "email", 320);
        var at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == email.Length - 1 || email.IndexOf('@', at + 1) >= 0)
        {
            throw new PlatformValidationException("Email address is not valid.");
        }

        return email;
    }

    public static string RequireIdempotencyKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length is < 8 or > PlatformLimits.MaxIdLength
            || !IdPattern.IsMatch(value))
        {
            throw new PlatformValidationException("Idempotency key must be 8 to 128 safe identifier characters.");
        }

        return value;
    }

    public static string RequireSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Sha256Pattern.IsMatch(value))
        {
            throw new PlatformValidationException("SHA-256 digest must be 64 hexadecimal characters.");
        }

        return value.ToLowerInvariant();
    }

    public static string RequireErrorCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 64
            || !ErrorCodePattern.IsMatch(value))
        {
            throw new PlatformValidationException("Error code must be a bounded lower-case identifier.");
        }

        return value;
    }

    public static string? OptionalReason(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireText(value, "reason", PlatformLimits.MaxReasonLength);
    }

    public static string RequireChoice(string? value, string name, IReadOnlyCollection<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value) || !allowed.Contains(value, StringComparer.Ordinal))
        {
            throw new PlatformValidationException($"{name} is not valid.");
        }

        return value;
    }

    public static PlatformActor RequireActor(PlatformActor? actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireChoice(actor.ActorType, "actorType", PlatformActorTypes.All);
        RequireId(actor.ActorId, "actorId");
        return actor;
    }

    public static PlatformActor RequireOperatorActor(PlatformActor? actor)
    {
        var required = RequireActor(actor);
        if (required.ActorType != PlatformActorTypes.PlatformOperator)
        {
            throw new PlatformAccessDeniedException("This operation requires a platform operator actor.");
        }

        return required;
    }

    public static PlatformModuleScope RequireModuleScope(PlatformModuleScope? scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        RequireId(scope.AccountId, nameof(scope.AccountId));
        RequireId(scope.OrganizationId, nameof(scope.OrganizationId));
        return scope;
    }

    public static PlatformAuditEventRecord Audit(
        DateTimeOffset now,
        PlatformActor actor,
        string action,
        string targetType,
        string targetId,
        string? accountId = null,
        string? organizationId = null,
        string outcome = PlatformAuditOutcomes.Succeeded,
        string? reason = null,
        string? metadataJson = null)
    {
        RequireActor(actor);
        RequireText(action, "action", 128);
        RequireText(targetType, "targetType", 64);
        RequireId(targetId, "targetId");
        if (accountId is not null)
        {
            RequireId(accountId, nameof(accountId));
        }

        if (organizationId is not null)
        {
            RequireId(organizationId, nameof(organizationId));
        }

        if (metadataJson is not null && metadataJson.Length > PlatformLimits.MaxMetadataJsonLength)
        {
            throw new PlatformValidationException("Audit metadata is too large.");
        }

        return new PlatformAuditEventRecord(
            NewId("aud"),
            now,
            actor.ActorType,
            actor.ActorId,
            action,
            accountId,
            organizationId,
            targetType,
            targetId,
            outcome,
            reason,
            metadataJson);
    }

    public static AccountTransitionPlan GetAccountTransitionPlan(string action)
    {
        RequireChoice(action, "action", TenantLifecycleActions.All);
        return action switch
        {
            TenantLifecycleActions.ActivateAccount => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.AccountActivated,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountStatuses.Pending] = AccountStatuses.Active,
                },
                SetActivatedAt: true),
            TenantLifecycleActions.StartGrace => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.AccountGraceStarted,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountStatuses.Active] = AccountStatuses.Grace,
                }),
            TenantLifecycleActions.SuspendAccount => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.AccountSuspended,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountStatuses.Active] = AccountStatuses.Suspended,
                    [AccountStatuses.Grace] = AccountStatuses.Suspended,
                }),
            TenantLifecycleActions.ResumeAccount => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.AccountResumed,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountStatuses.Suspended] = AccountStatuses.Active,
                }),
            TenantLifecycleActions.RequestTermination => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.AccountTerminationRequested,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountStatuses.Active] = AccountStatuses.Terminating,
                    [AccountStatuses.Grace] = AccountStatuses.Terminating,
                    [AccountStatuses.Suspended] = AccountStatuses.Terminating,
                }),
            TenantLifecycleActions.CompleteTermination => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.AccountTerminated,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountStatuses.Terminating] = AccountStatuses.Terminated,
                },
                SetTerminatedAt: true),
            TenantLifecycleActions.CompleteDeletion => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.AccountDeleted,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountStatuses.Terminated] = AccountStatuses.Deleted,
                }),
            TenantLifecycleActions.DisableOrganization => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.OrganizationDisabled,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountOrganizationStatuses.Active] = AccountOrganizationStatuses.Disabled,
                }),
            TenantLifecycleActions.EnableOrganization => new AccountTransitionPlan(
                action,
                TenantLifecycleEventTypes.OrganizationEnabled,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [AccountOrganizationStatuses.Disabled] = AccountOrganizationStatuses.Active,
                }),
            _ => throw new PlatformValidationException("Lifecycle action is not supported."),
        };
    }

    public static bool IsOrganizationAction(string action) =>
        action is TenantLifecycleActions.DisableOrganization or TenantLifecycleActions.EnableOrganization;

    public static void RequireObjectStorageScope(ObjectStorageScope? scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        RequireId(scope.AccountId, nameof(scope.AccountId));
        RequireId(scope.OrganizationId, nameof(scope.OrganizationId));
    }

    public static string RequireRelativeObjectKey(string? relativeKey)
    {
        if (string.IsNullOrWhiteSpace(relativeKey)
            || relativeKey.Length > 512
            || relativeKey.StartsWith('/')
            || relativeKey.EndsWith('/')
            || relativeKey.Contains('\\')
            || relativeKey.Contains("//", StringComparison.Ordinal))
        {
            throw new PlatformValidationException("Object key must be a relative forward-slash key.");
        }

        var segments = relativeKey.Split('/');
        if (segments.Length == 0 || segments.Length > 16)
        {
            throw new PlatformValidationException("Object key has an invalid segment count.");
        }

        foreach (var segment in segments)
        {
            if (segment is "." or ".." || !ObjectKeySegmentPattern.IsMatch(segment))
            {
                throw new PlatformValidationException("Object key contains an invalid segment.");
            }
        }

        return relativeKey;
    }

    public static string BuildObjectKey(PlatformModuleScope scope, string relativeKey)
    {
        RequireModuleScope(scope);
        return $"tenants/{scope.AccountId}/{scope.OrganizationId}/{RequireRelativeObjectKey(relativeKey)}";
    }

    public static string RequireEntityId(string? value, string name)
    {
        return RequireId(value, name);
    }
}
