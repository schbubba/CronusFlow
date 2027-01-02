using CronusFlow.Platform;

namespace CronusFlow.Identity;

/// <summary>
/// Resolves an immutable tenant context from a verified active account
/// membership and an active account+organization link. Client selectors are
/// checked against stored state and are never treated as proof of access.
/// </summary>
public sealed class TenantResolutionService : ITenantResolutionService
{
    private readonly AccountService _accounts;
    private readonly IPlatformClock _clock;
    private readonly IHostedAuditSink? _auditSink;

    public TenantResolutionService(
        AccountService accounts,
        IPlatformClock clock,
        IHostedAuditSink? auditSink = null)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _accounts = accounts;
        _auditSink = auditSink;
    }

    public async Task<TenantContext> ResolveAsync(
        TenantResolutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await ResolveCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HostedIdentityException exception)
        {
            if (_auditSink is not null)
            {
                var accountId = HostedAuditEvents.SafeId(request.AccountId);
                var organizationId = HostedAuditEvents.SafeId(request.OrganizationId);
                var principalId = HostedAuditEvents.SafeId(request.PrincipalId);
                var actor = principalId is null
                    ? PlatformActor.System("hosted_tenant_resolution")
                    : PlatformActor.Customer(principalId);
                var audit = HostedAuditEvents.Create(
                    _clock.UtcNow,
                    actor,
                    "hosted.tenant.resolve",
                    "tenant_context",
                    HostedAuditEvents.SafeTargetId(accountId ?? organizationId, "tenant_resolution"),
                    accountId,
                    organizationId,
                    PlatformAuditOutcomes.Denied,
                    exception.Code);
                try
                {
                    await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Preserve the original tenant denial if the denial audit write fails.
                }
            }

            throw;
        }
    }

    private async Task<TenantContext> ResolveCoreAsync(
        TenantResolutionRequest request,
        CancellationToken cancellationToken)
    {
        var accountId = RequireSelector(request.AccountId, "account");
        var organizationId = RequireSelector(request.OrganizationId, "organization");
        if (string.IsNullOrWhiteSpace(request.PrincipalId))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TenantForbidden,
                403,
                "A verified customer principal is required.");
        }

        var principalId = request.PrincipalId.Trim();
        CustomerAccountRecord account;
        try
        {
            account = await _accounts.GetAccountAsync(accountId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PlatformNotFoundException)
        {
            throw TenantNotFound();
        }
        catch (PlatformValidationException)
        {
            throw TenantNotFound();
        }

        switch (account.Status)
        {
            case AccountStatuses.Active:
            case AccountStatuses.Grace:
                break;
            case AccountStatuses.Suspended:
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.AccountSuspended,
                    403,
                    "The customer account is suspended.");
            case AccountStatuses.Terminating:
            case AccountStatuses.Terminated:
            case AccountStatuses.Deleted:
                throw TenantNotFound();
            default:
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.TenantForbidden,
                    403,
                    "The customer account is not active.");
        }

        var links = await _accounts.ListOrganizationLinksAsync(accountId, cancellationToken)
            .ConfigureAwait(false);
        var organizationLinks = links
            .Where(link => string.Equals(link.OrganizationId, organizationId, StringComparison.Ordinal))
            .ToArray();
        if (organizationLinks.Length == 0 || organizationLinks.All(link =>
                link.Status == AccountOrganizationStatuses.Removed))
        {
            throw TenantNotFound();
        }

        var link = organizationLinks.FirstOrDefault(item =>
                item.Status == AccountOrganizationStatuses.Active)
            ?? organizationLinks.First(item => item.Status == AccountOrganizationStatuses.Disabled);
        if (link.Status == AccountOrganizationStatuses.Disabled)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.OrganizationDisabled,
                403,
                "The organization is disabled for this account.");
        }

        if (link.Status != AccountOrganizationStatuses.Active)
        {
            throw TenantNotFound();
        }

        var members = await _accounts.ListMembersAsync(accountId, cancellationToken)
            .ConfigureAwait(false);
        AccountMemberRecord? member;
        if (request.AccountMemberId is not null)
        {
            if (string.IsNullOrWhiteSpace(request.AccountMemberId))
            {
                throw TenantForbidden();
            }

            var requestedMemberId = request.AccountMemberId.Trim();
            member = members.FirstOrDefault(item =>
                string.Equals(item.AccountMemberId, requestedMemberId, StringComparison.Ordinal));
            if (member is null
                || !string.Equals(member.UserId, principalId, StringComparison.Ordinal)
                || member.Status != AccountMemberStatuses.Active)
            {
                throw TenantForbidden();
            }
        }
        else
        {
            member = members.FirstOrDefault(item =>
                string.Equals(item.UserId, principalId, StringComparison.Ordinal)
                && item.Status == AccountMemberStatuses.Active);
            if (member is null)
            {
                throw TenantForbidden();
            }
        }

        if (member.Status != AccountMemberStatuses.Active)
        {
            throw TenantForbidden();
        }

        var requestId = string.IsNullOrWhiteSpace(request.RequestId)
            ? $"req_{Guid.NewGuid():N}"
            : request.RequestId.Trim();
        var jobId = string.IsNullOrWhiteSpace(request.JobId)
            ? null
            : request.JobId.Trim();

        return new TenantContext
        {
            OrganizationId = organizationId,
            AccountId = accountId,
            PrincipalId = member.UserId,
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            AccountMemberId = member.AccountMemberId,
            RequestId = requestId,
            JobId = jobId,
            SupportGrantId = null,
        };
    }

    private static string RequireSelector(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw TenantNotFound();
        }

        var trimmed = value.Trim();
        if (trimmed.Length > PlatformLimits.MaxIdLength
            || trimmed.Any(character => !char.IsLetterOrDigit(character)
                && character is not ('_' or '-' or '.' or ':')))
        {
            throw TenantNotFound();
        }

        return trimmed;
    }

    private static HostedIdentityException TenantNotFound() =>
        new(
            HostedIdentityErrorCodes.TenantNotFound,
            404,
            "The customer account or organization was not found.");

    private static HostedIdentityException TenantForbidden() =>
        new(
            HostedIdentityErrorCodes.TenantForbidden,
            403,
            "An active membership in this customer account is required.");
}
