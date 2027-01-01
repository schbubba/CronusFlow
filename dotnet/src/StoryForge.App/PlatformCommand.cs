using System.Collections;
using System.Text.Json;
using StoryForge.Data;
using StoryForge.Platform;
using StoryForge.Platform.Data;

namespace StoryForge.App;

/// <summary>Operator control-plane commands. No hosted customer HTTP route is enabled here.</summary>
public static class PlatformCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public const string Help =
        "Use 'platform <bootstrap|status|account|job|lifecycle|ownership|audit>' with --data <hosted-dir>.\n"
        + "  platform bootstrap --id <operatorId> --issuer <issuer> --subject <subject> --name <name> --email <email>\n"
        + "      [--requested-by <operatorId>] --data <dir> [--json]\n"
        + "  platform status --data <dir> [--json]\n"
        + "  platform account create --operator <op> --account <id> --name <name> --slug <slug> --region <region>\n"
        + "      --billing-email <email> [--legal-name <name>] [--isolation <tier>] --data <dir> [--json]\n"
        + "  platform account list --operator <op> [--limit <n>] --data <dir> [--json]\n"
        + "  platform account show --operator <op> --account <id> --data <dir> [--json]\n"
        + "  platform account add-member --operator <op> --account <id> --member <id> --user <userId> --data <dir> [--json]\n"
        + "  platform account accept-member --operator <op> --account <id> --member <id> --data <dir> [--json]\n"
        + "  platform account grant-role --operator <op> --account <id> --member <id> --role <role> [--reason <text>] --data <dir> [--json]\n"
        + "  platform account revoke-role --operator <op> --account <id> --assignment <id> [--reason <text>] --data <dir> [--json]\n"
        + "  platform account link-organization --operator <op> --account <id> --organization <id> --relationship <primary|subordinate> --data <dir> [--json]\n"
        + "  platform job enqueue-account --operator <op> --idempotency <key> --account <id> --organization <orgId>\n"
        + "      --organization-name <name> --name <display> --slug <slug> --region <region> --billing-email <email>\n"
        + "      --owner-user <userId> [--legal-name <name>] [--isolation <tier>] --data <dir> [--json]\n"
        + "  platform job list --operator <op> [--limit <n>] --data <dir> [--json]\n"
        + "  platform job show --operator <op> --job <id> --data <dir> [--json]\n"
        + "  platform job run --operator <op> --worker <id> --data <dir> [--json]\n"
        + "  platform lifecycle account --operator <op> --account <id> --action <action> [--reason <text>] --data <dir> [--json]\n"
        + "  platform lifecycle organization --operator <op> --account <id> --organization <id> --action <disable_organization|enable_organization> --data <dir> [--json]\n"
        + "  platform ownership request --operator <op> --transfer <id> --account <id> --kind <account_owner|organization_move>\n"
        + "      [--organization <id>] [--target-account <id>] [--current-owner <memberId>] [--proposed-user <userId>]\n"
        + "      [--proposed-member <memberId>] [--organization-owner <memberId>] --reason <text> --data <dir> [--json]\n"
        + "  platform ownership consent --transfer <id> --kind <current_owner|proposed_owner|organization_owner|target_account_owner>\n"
        + "      --customer <memberId> --data <dir> [--json]\n"
        + "  platform ownership approve --operator <op> --transfer <id> [--note <text>] --data <dir> [--json]\n"
        + "  platform ownership complete --operator <op> --transfer <id> --data <dir> [--json]\n"
        + "  platform ownership cancel --operator <op> --transfer <id> [--reason <text>] --data <dir> [--json]\n"
        + "  platform ownership show --operator <op> --transfer <id> --data <dir> [--json]\n"
        + "  platform ownership list --operator <op> --account <id> --data <dir> [--json]\n"
        + "  platform audit list --operator <op> [--limit <n>] --data <dir> [--json]";

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            await output.WriteLineAsync(Help).ConfigureAwait(false);
            return 0;
        }

        try
        {
            var result = await ExecuteAsync(args, cancellationToken).ConfigureAwait(false);
            await WriteAsync(output, result.Value, result.Json).ConfigureAwait(false);
            return 0;
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }
        catch (PlatformValidationException exception)
        {
            await error.WriteLineAsync($"{exception.Code}: {exception.Message}").ConfigureAwait(false);
            return 3;
        }
        catch (PlatformConflictException exception)
        {
            await error.WriteLineAsync($"{exception.Code}: {exception.Message}").ConfigureAwait(false);
            return 3;
        }
        catch (PlatformNotFoundException exception)
        {
            await error.WriteLineAsync($"{exception.Code}: {exception.Message}").ConfigureAwait(false);
            return 3;
        }
        catch (PlatformAccessDeniedException exception)
        {
            await error.WriteLineAsync($"{exception.Code}: {exception.Message}").ConfigureAwait(false);
            return 3;
        }
        catch (PlatformInvalidTransitionException exception)
        {
            await error.WriteLineAsync($"{exception.Code}: {exception.Message}").ConfigureAwait(false);
            return 3;
        }
        catch (Exception exception) when (exception is StoryForgeSchemaException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 3;
        }
    }

    private static async Task<(object? Value, bool Json)> ExecuteAsync(string[] args, CancellationToken cancellationToken)
    {
        var command = args[0];
        return command switch
        {
            "bootstrap" => await BootstrapAsync(Parse(args[1..]), cancellationToken).ConfigureAwait(false),
            "status" => await StatusAsync(Parse(args[1..]), cancellationToken).ConfigureAwait(false),
            "account" => await AccountAsync(args, cancellationToken).ConfigureAwait(false),
            "job" => await JobAsync(args, cancellationToken).ConfigureAwait(false),
            "lifecycle" => await LifecycleAsync(args, cancellationToken).ConfigureAwait(false),
            "ownership" => await OwnershipAsync(args, cancellationToken).ConfigureAwait(false),
            "audit" => await AuditAsync(args, cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentException($"Unknown platform command '{command}'. {Help}"),
        };
    }

    private static async Task<(object? Value, bool Json)> BootstrapAsync(
        IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken)
    {
        var plane = await CreatePlaneAsync(options, cancellationToken).ConfigureAwait(false);
        var request = new BootstrapOperatorRequest(
            Require(options, "id"),
            Require(options, "issuer"),
            Require(options, "subject"),
            Require(options, "name"),
            Require(options, "email"),
            Optional(options, "requested-by"));
        var result = await plane.Admin.BootstrapOperatorAsync(request, cancellationToken).ConfigureAwait(false);
        return (result, HasFlag(options, "json"));
    }

    private static async Task<(object? Value, bool Json)> StatusAsync(
        IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken)
    {
        var plane = await CreatePlaneAsync(options, cancellationToken).ConfigureAwait(false);
        var result = await plane.Admin.GetHealthAsync(cancellationToken).ConfigureAwait(false);
        return (result, HasFlag(options, "json"));
    }

    private static async Task<(object? Value, bool Json)> AccountAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length < 2)
        {
            throw new ArgumentException(Help);
        }

        var action = args[1];
        var options = Parse(args[2..]);
        var plane = await CreatePlaneAsync(options, cancellationToken).ConfigureAwait(false);
        var actor = PlatformActor.Operator(Require(options, "operator"));
        object? result;
        switch (action)
        {
            case "create":
                result = await plane.Admin.CreateAccountAsync(
                    new CreateCustomerAccountRequest(
                        actor,
                        Require(options, "account"),
                        Require(options, "name"),
                        Optional(options, "legal-name"),
                        Require(options, "slug"),
                        Optional(options, "isolation") ?? IsolationTiers.Pooled,
                        Require(options, "region"),
                        Require(options, "billing-email")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "list":
                result = await plane.Admin.ListAccountsAsync(
                    actor.ActorId,
                    OptionalInt(options, "limit") ?? 50,
                    cancellationToken).ConfigureAwait(false);
                break;
            case "show":
                result = await plane.Admin.GetAccountAsync(actor.ActorId, Require(options, "account"), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "add-member":
                result = await plane.Admin.AddAccountMemberAsync(
                    new AddAccountMemberRequest(actor, Require(options, "account"), Require(options, "member"), Require(options, "user")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "accept-member":
                result = await plane.Admin.AcceptAccountMembershipAsync(
                    new AcceptAccountMembershipRequest(actor, Require(options, "account"), Require(options, "member")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "grant-role":
                result = await plane.Admin.GrantAccountRoleAsync(
                    new GrantAccountRoleRequest(
                        actor,
                        Require(options, "account"),
                        Require(options, "member"),
                        Require(options, "role"),
                        Optional(options, "reason")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "revoke-role":
                result = await plane.Admin.RevokeAccountRoleAsync(
                    new RevokeAccountRoleRequest(
                        actor,
                        Require(options, "account"),
                        Require(options, "assignment"),
                        Optional(options, "reason")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "link-organization":
                result = await plane.Admin.LinkOrganizationAsync(
                    new LinkOrganizationRequest(
                        actor,
                        Require(options, "account"),
                        Require(options, "organization"),
                        Require(options, "relationship")),
                    cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentException($"Unknown platform account action '{action}'. {Help}");
        }

        return (result, HasFlag(options, "json"));
    }

    private static async Task<(object? Value, bool Json)> JobAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length < 2)
        {
            throw new ArgumentException(Help);
        }

        var action = args[1];
        var options = Parse(args[2..]);
        var plane = await CreatePlaneAsync(options, cancellationToken).ConfigureAwait(false);
        PlatformActor actor;
        object? result;
        switch (action)
        {
            case "enqueue-account":
                actor = PlatformActor.Operator(Require(options, "operator"));
                result = await plane.Admin.EnqueueCreateAccountAsync(
                    new EnqueueCreateAccountRequest(
                        actor,
                        Require(options, "idempotency"),
                        Optional(options, "job-id"),
                        Require(options, "account"),
                        Require(options, "organization"),
                        Require(options, "organization-name"),
                        Require(options, "name"),
                        Optional(options, "legal-name"),
                        Require(options, "slug"),
                        Optional(options, "isolation") ?? IsolationTiers.Pooled,
                        Require(options, "region"),
                        Require(options, "billing-email"),
                        Require(options, "owner-user")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "list":
                actor = PlatformActor.Operator(Require(options, "operator"));
                result = await plane.Admin.ListJobsAsync(
                    actor.ActorId,
                    OptionalInt(options, "limit") ?? 50,
                    cancellationToken).ConfigureAwait(false);
                break;
            case "show":
                actor = PlatformActor.Operator(Require(options, "operator"));
                result = await plane.Admin.GetJobAsync(actor.ActorId, Require(options, "job"), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "run":
                actor = PlatformActor.Operator(Require(options, "operator"));
                result = await plane.Admin.RunNextJobAsync(
                    new RunProvisioningJobRequest(actor, Require(options, "worker")),
                    cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentException($"Unknown platform job action '{action}'. {Help}");
        }

        return (result, HasFlag(options, "json"));
    }

    private static async Task<(object? Value, bool Json)> LifecycleAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length < 2)
        {
            throw new ArgumentException(Help);
        }

        var scope = args[1];
        var options = Parse(args[2..]);
        var plane = await CreatePlaneAsync(options, cancellationToken).ConfigureAwait(false);
        var actor = PlatformActor.Operator(Require(options, "operator"));
        object? result;
        switch (scope)
        {
            case "account":
                result = await plane.Admin.TransitionAccountAsync(
                    new AccountTransitionRequest(
                        Require(options, "account"),
                        Require(options, "action"),
                        actor,
                        Optional(options, "reason")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "organization":
                result = await plane.Admin.TransitionOrganizationAsync(
                    new OrganizationTransitionRequest(
                        Require(options, "account"),
                        Require(options, "organization"),
                        Require(options, "action"),
                        actor,
                        Optional(options, "reason")),
                    cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentException($"Unknown platform lifecycle scope '{scope}'. {Help}");
        }

        return (result, HasFlag(options, "json"));
    }

    private static async Task<(object? Value, bool Json)> OwnershipAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length < 2)
        {
            throw new ArgumentException(Help);
        }

        var action = args[1];
        var options = Parse(args[2..]);
        var plane = await CreatePlaneAsync(options, cancellationToken).ConfigureAwait(false);
        object? result;
        switch (action)
        {
            case "request":
            {
                var actor = platformActor(options);
                result = await plane.Admin.RequestOwnershipTransferAsync(
                    new RequestOwnershipTransferRequest(
                        actor,
                        Require(options, "transfer"),
                        Require(options, "account"),
                        Require(options, "kind"),
                        Optional(options, "organization"),
                        Optional(options, "target-account"),
                        Optional(options, "current-owner"),
                        Optional(options, "proposed-user"),
                        Optional(options, "proposed-member"),
                        Require(options, "reason"),
                        Optional(options, "organization-owner")),
                    cancellationToken).ConfigureAwait(false);
                break;
            }
            case "consent":
                result = await plane.Admin.RecordOwnershipTransferConsentAsync(
                    new RecordOwnershipTransferConsentRequest(
                        PlatformActor.Customer(Require(options, "customer")),
                        Require(options, "transfer"),
                        Require(options, "kind")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "approve":
                result = await plane.Admin.ApproveOwnershipTransferAsync(
                    new ApproveOwnershipTransferRequest(
                        platformActor(options),
                        Require(options, "transfer"),
                        Optional(options, "note")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "complete":
                result = await plane.Admin.CompleteOwnershipTransferAsync(
                    new CompleteOwnershipTransferRequest(platformActor(options), Require(options, "transfer")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "cancel":
                result = await plane.Admin.CancelOwnershipTransferAsync(
                    new CancelOwnershipTransferRequest(
                        platformActor(options),
                        Require(options, "transfer"),
                        Optional(options, "reason")),
                    cancellationToken).ConfigureAwait(false);
                break;
            case "show":
            {
                var actor = platformActor(options);
                result = await plane.Admin.GetOwnershipTransferAsync(
                    actor.ActorId,
                    Require(options, "transfer"),
                    cancellationToken).ConfigureAwait(false);
                break;
            }
            case "list":
            {
                var actor = platformActor(options);
                result = await plane.Admin.ListOwnershipTransfersAsync(
                    actor.ActorId,
                    Require(options, "account"),
                    cancellationToken).ConfigureAwait(false);
                break;
            }
            default:
                throw new ArgumentException($"Unknown platform ownership action '{action}'. {Help}");
        }

        return (result, HasFlag(options, "json"));
    }

    private static async Task<(object? Value, bool Json)> AuditAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length < 2 || args[1] != "list")
        {
            throw new ArgumentException(Help);
        }

        var options = Parse(args[2..]);
        var plane = await CreatePlaneAsync(options, cancellationToken).ConfigureAwait(false);
        var actor = platformActor(options);
        var result = await plane.Admin.ListAuditEventsAsync(
            actor.ActorId,
            OptionalInt(options, "limit") ?? 50,
            cancellationToken).ConfigureAwait(false);
        return (result, HasFlag(options, "json"));
    }

    private static async Task<PlatformControlPlane> CreatePlaneAsync(
        IReadOnlyDictionary<string, string> options,
        CancellationToken cancellationToken)
    {
        var dataDirectory = Require(options, "data");
        var startup = await PlatformHostedStartup.InitializeAsync(dataDirectory, cancellationToken)
            .ConfigureAwait(false);
        return new PlatformControlPlane(startup.DatabasePath);
    }

    private static PlatformActor platformActor(IReadOnlyDictionary<string, string> options) =>
        PlatformActor.Operator(Require(options, "operator"));

    private static Dictionary<string, string> Parse(IReadOnlyList<string> args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal) || argument.Length <= 2)
            {
                throw new ArgumentException($"Unexpected platform argument '{argument}'. {Help}");
            }

            var name = argument[2..];
            if (name == "json")
            {
                options[name] = "true";
                continue;
            }

            if (index + 1 >= args.Count)
            {
                throw new ArgumentException($"Platform option '--{name}' needs a value.");
            }

            options[name] = args[index + 1];
            index++;
        }

        return options;
    }

    private static string Require(IReadOnlyDictionary<string, string> options, string name)
    {
        if (!options.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Platform option '--{name}' is required.");
        }

        return value;
    }

    private static string? Optional(IReadOnlyDictionary<string, string> options, string name) =>
        options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private static bool HasFlag(IReadOnlyDictionary<string, string> options, string name) =>
        options.ContainsKey(name);

    private static int? OptionalInt(IReadOnlyDictionary<string, string> options, string name)
    {
        var value = Optional(options, name);
        if (value is null)
        {
            return null;
        }

        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            || parsed <= 0)
        {
            throw new ArgumentException($"Platform option '--{name}' must be a positive integer.");
        }

        return parsed;
    }

    private static async Task WriteAsync(TextWriter output, object? value, bool json)
    {
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(value, JsonOptions)).ConfigureAwait(false);
            return;
        }

        switch (value)
        {
            case null:
                await output.WriteLineAsync("No provisioning job was available.").ConfigureAwait(false);
                break;
            case PlatformHealthReport health:
                await output.WriteLineAsync($"module: {health.Module}").ConfigureAwait(false);
                await output.WriteLineAsync($"schema: {health.SchemaVersion} ready={health.SchemaReady}").ConfigureAwait(false);
                await output.WriteLineAsync($"operators: {health.OperatorCount}").ConfigureAwait(false);
                await output.WriteLineAsync($"accounts: {health.AccountCount} active={health.ActiveAccountCount}").ConfigureAwait(false);
                await output.WriteLineAsync($"pendingProvisioningJobs: {health.PendingProvisioningJobCount}").ConfigureAwait(false);
                await output.WriteLineAsync($"defaultRegion: {health.DefaultRegion}").ConfigureAwait(false);
                await output.WriteLineAsync($"sharedOrgLocalExposed: {health.SharedOrgLocalExposed}").ConfigureAwait(false);
                await output.WriteLineAsync($"hostedTrafficEnabled: {health.HostedTrafficEnabled} hostedBillingEnabled: {health.BillingEnabled}").ConfigureAwait(false);
                break;
            case IEnumerable enumerable and not string:
                foreach (var item in enumerable)
                {
                    await output.WriteLineAsync(item?.ToString() ?? string.Empty).ConfigureAwait(false);
                }

                break;
            default:
                await output.WriteLineAsync(value.ToString() ?? string.Empty).ConfigureAwait(false);
                break;
        }
    }
}
