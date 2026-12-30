using System.Globalization;
using System.Text.RegularExpressions;

namespace StoryForge.Workforce;

internal static class WorkforceRules
{
    private static readonly Regex SafeIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SafeCodePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string RequireOrganizationId(string? value) =>
        RequireId(value, "organizationId");

    internal static string RequireId(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > WorkforceLimits.MaxIdLength
            || !SafeIdPattern.IsMatch(value))
        {
            throw new WorkforceValidationException(
                $"{field} must be a bounded safe identifier.");
        }

        return value;
    }

    internal static string RequirePrincipalId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > WorkforceLimits.MaxPrincipalIdLength
            || value.Any(char.IsControl))
        {
            throw new WorkforceValidationException("actorPrincipalId is required.");
        }

        return value.Trim();
    }

    internal static string RequireText(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new WorkforceValidationException($"{field} is required.");
        }

        return NormalizeText(value, field, maxLength)!;
    }

    internal static string? NormalizeText(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > maxLength || normalized.Any(char.IsControl))
        {
            throw new WorkforceValidationException(
                $"{field} must be at most {maxLength} characters and contain no control characters.");
        }

        return normalized;
    }

    internal static string RequireCode(string? value, string field = "code")
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length > WorkforceLimits.MaxCodeLength
            || !SafeCodePattern.IsMatch(value.Trim()))
        {
            throw new WorkforceValidationException(
                $"{field} must be a bounded safe code.");
        }

        return value.Trim();
    }

    internal static string RequireKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length > WorkforceLimits.MaxKeyLength
            || !SafeCodePattern.IsMatch(value.Trim()))
        {
            throw new WorkforceValidationException("key must be a bounded safe key.");
        }

        return value.Trim().ToLowerInvariant();
    }

    internal static string RequireCapabilityCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length > WorkforceLimits.MaxCapabilityCodeLength
            || !SafeCodePattern.IsMatch(value.Trim()))
        {
            throw new WorkforceValidationException(
                "capabilityCode must be a bounded safe code.",
                WorkforceErrorCodes.CapabilityInvalid);
        }

        return value.Trim();
    }

    internal static string RequireOneOf(string? value, string field, Func<string?, bool> valid)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new WorkforceValidationException($"{field} is required.");
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!valid(normalized))
        {
            throw new WorkforceValidationException(
                $"{field} is not a supported value.");
        }

        return normalized;
    }

    internal static string? NormalizeOneOf(
        string? value,
        string field,
        Func<string?, bool> valid)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireOneOf(value, field, valid);
    }

    internal static DateOnly RequireDate(DateOnly value, string field)
    {
        if (value == default)
        {
            throw new WorkforceValidationException($"{field} is required.");
        }

        return value;
    }

    internal static void RequireDateRange(
        DateOnly from,
        DateOnly? to,
        string code,
        bool inclusive = true)
    {
        if (to is null)
        {
            return;
        }

        if (inclusive ? to.Value < from : to.Value <= from)
        {
            throw new WorkforceValidationException(
                inclusive
                    ? "endDate must not be earlier than startDate."
                    : "effectiveTo must be later than effectiveFrom.",
                code);
        }
    }

    internal static string RequireDefinitionVersion(string? value)
    {
        var text = NormalizeText(value, "definitionVersion", WorkforceLimits.MaxDefinitionVersionLength)
            ?? throw new WorkforceValidationException("definitionVersion is required.");
        var parts = text.Split('.');
        if (parts.Length != 3
            || parts.Any(part => part.Length == 0 || part.Any(ch => !char.IsAsciiDigit(ch))))
        {
            throw new WorkforceValidationException(
                "definitionVersion must be a semantic version such as 1.0.0.");
        }

        return text;
    }

    internal static int RequirePositive(int value, string field)
    {
        if (value < 1)
        {
            throw new WorkforceValidationException($"{field} must be positive.");
        }

        return value;
    }

    internal static int RequireRowVersion(int value)
    {
        if (value < 1)
        {
            throw new WorkforceValidationException("expectedRowVersion must be positive.");
        }

        return value;
    }

    internal static string NewMemberId() => "member_" + Guid.NewGuid().ToString("N");

    internal static string NewEngagementId() => "engagement_" + Guid.NewGuid().ToString("N");

    internal static string NewContactPointId() => "contact_" + Guid.NewGuid().ToString("N");

    internal static string NewDefinitionId() => "agentdef_" + Guid.NewGuid().ToString("N");

    internal static string NewAgentId() => "agent_" + Guid.NewGuid().ToString("N");

    internal static string NewCapabilityId() => "capability_" + Guid.NewGuid().ToString("N");

    internal static string NewBindingId() => "binding_" + Guid.NewGuid().ToString("N");

    internal static string NewLifecycleEventId() => "agent_event_" + Guid.NewGuid().ToString("N");

    internal static string NewAssignmentId() => "agent_assignment_" + Guid.NewGuid().ToString("N");

    internal static string NewJobDefinitionId() => "job_" + Guid.NewGuid().ToString("N");

    internal static string NewJobVersionId() => "jobver_" + Guid.NewGuid().ToString("N");

    internal static string NewDutyId() => "duty_" + Guid.NewGuid().ToString("N");

    internal static string NewBridgeRunId() => "bridge_run_" + Guid.NewGuid().ToString("N");

    internal static string NewBridgeRecordId() => "bridge_rec_" + Guid.NewGuid().ToString("N");

    internal static string NewPositionId() => "pos_" + Guid.NewGuid().ToString("N");

    internal static string NewPositionResponsibilityId() =>
        "posresp_" + Guid.NewGuid().ToString("N");

    internal static string NewPositionReportingId() =>
        "posreport_" + Guid.NewGuid().ToString("N");

    internal static string NewPositionAssignmentId() =>
        "posassign_" + Guid.NewGuid().ToString("N");

    internal static string NewReportingLineId() =>
        "reportline_" + Guid.NewGuid().ToString("N");

    internal static string FormatDate(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
