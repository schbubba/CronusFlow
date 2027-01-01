namespace StoryForge.Platform;

public static class ObjectStorageContract
{
    public const int MaxContentTypeLength = 128;
    public const int MaxMetadataItems = 16;
    public const int MaxMetadataKeyLength = 64;
    public const int MaxMetadataValueLength = 256;

    public static string ValidatePutRequest(ObjectStoragePutRequest? request, string? idempotencyKey)
    {
        ArgumentNullException.ThrowIfNull(request);
        validateScopeAndKey(request.Scope, request.RelativeKey);
        var key = RequireIdempotencyKey(idempotencyKey);
        if (request.Content is null)
        {
            throw new PlatformValidationException("Object content is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ContentType)
            || request.ContentType.Length > MaxContentTypeLength
            || request.ContentType.Any(char.IsControl)
            || !request.ContentType.Contains('/', StringComparison.Ordinal))
        {
            throw new PlatformValidationException("Object content type must be a bounded media type.");
        }

        if (!Enum.IsDefined(request.RetentionClass))
        {
            throw new PlatformValidationException("Object retention class is not valid.");
        }

        if (request.Metadata is not null)
        {
            if (request.Metadata.Count > MaxMetadataItems)
            {
                throw new PlatformValidationException("Object metadata has too many entries.");
            }

            foreach (var pair in request.Metadata)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)
                    || pair.Key.Length > MaxMetadataKeyLength
                    || pair.Key.Any(char.IsControl)
                    || pair.Value is null
                    || pair.Value.Length > MaxMetadataValueLength
                    || pair.Value.Any(char.IsControl))
                {
                    throw new PlatformValidationException("Object metadata entry is not valid.");
                }
            }
        }

        return key;
    }

    public static void ValidateScopeAndKey(ObjectStorageScope? scope, string? relativeKey) =>
        validateScopeAndKey(scope, relativeKey);

    public static string BuildKey(ObjectStorageScope? scope, string? relativeKey)
    {
        validateScopeAndKey(scope, relativeKey);
        return $"tenants/{scope!.AccountId}/{scope.OrganizationId}/{relativeKey}";
    }

    public static string RequireIdempotencyKey(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)
            || idempotencyKey.Length is < 8 or > PlatformLimits.MaxIdLength
            || idempotencyKey.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or ':' or '-')))
        {
            throw new PlatformValidationException("Object storage idempotency key is not valid.");
        }

        return idempotencyKey;
    }

    private static void validateScopeAndKey(ObjectStorageScope? scope, string? relativeKey)
    {
        PlatformRules.RequireObjectStorageScope(scope);
        _ = PlatformRules.RequireRelativeObjectKey(relativeKey);
    }
}

public sealed class PlatformModuleRegistry
{
    private readonly Dictionary<string, IPlatformModuleHook> _hooks = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private readonly Dictionary<string, PlatformModuleOperationEvidence> _completed = new(StringComparer.Ordinal);

    public IReadOnlyList<string> RegisteredModules => _order;

    public void Register(IPlatformModuleHook hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        var moduleName = PlatformRules.RequireChoice(
            hook.ModuleName,
            nameof(hook.ModuleName),
            PlatformModuleNames.All);
        if (_hooks.ContainsKey(moduleName))
        {
            throw new PlatformConflictException(
                $"Module hook '{moduleName}' is already registered.",
                PlatformErrorCodes.Duplicate);
        }

        _hooks.Add(moduleName, hook);
        _order.Add(moduleName);
    }

    public Task<PlatformModuleOperationReport> ProvisionAllAsync(
        PlatformModuleScope scope,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        ExecuteAllAsync("provision", scope, idempotencyKey, cancellationToken);

    public Task<PlatformModuleOperationReport> PurgeAllAsync(
        PlatformModuleScope scope,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        ExecuteAllAsync("purge", scope, idempotencyKey, cancellationToken);

    private async Task<PlatformModuleOperationReport> ExecuteAllAsync(
        string operation,
        PlatformModuleScope scope,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var requiredScope = PlatformRules.RequireModuleScope(scope);
        var key = PlatformRules.RequireIdempotencyKey(idempotencyKey);
        var evidence = new List<PlatformModuleOperationEvidence>();
        var failed = new List<string>();
        foreach (var moduleName in _order)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hook = _hooks[moduleName];
            var cacheKey = $"{operation}|{requiredScope.AccountId}|{requiredScope.OrganizationId}|{key}|{moduleName}";
            if (_completed.TryGetValue(cacheKey, out var completed))
            {
                evidence.Add(completed);
                continue;
            }

            PlatformModuleOperationEvidence item;
            try
            {
                item = operation == "provision"
                    ? await hook.ProvisionAsync(requiredScope, key, cancellationToken).ConfigureAwait(false)
                    : await hook.PurgeAsync(requiredScope, key, cancellationToken).ConfigureAwait(false);
                item = NormalizeEvidence(item, moduleName, operation, requiredScope, key);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var code = exception switch
                {
                    PlatformValidationException validation => validation.Code,
                    PlatformConflictException conflict => conflict.Code,
                    PlatformAccessDeniedException denied => denied.Code,
                    _ => "module_hook_failed",
                };
                var message = string.IsNullOrWhiteSpace(exception.Message)
                    ? "Module hook failed."
                    : new string(exception.Message.Where(character => !char.IsControl(character)).ToArray()).Trim();
                if (message.Length > PlatformLimits.MaxErrorSummaryLength)
                {
                    message = message[..PlatformLimits.MaxErrorSummaryLength];
                }

                item = new PlatformModuleOperationEvidence(
                    moduleName,
                    operation,
                    requiredScope,
                    key,
                    false,
                    0,
                    code,
                    message);
            }

            evidence.Add(item);
            if (item.Succeeded)
            {
                _completed[cacheKey] = item;
            }
            else
            {
                failed.Add(moduleName);
            }
        }

        var pending = PlatformModuleNames.All
            .Where(name => !_hooks.ContainsKey(name))
            .ToArray();
        return new PlatformModuleOperationReport(
            operation,
            requiredScope,
            key,
            failed.Count == 0,
            evidence,
            failed,
            pending,
            failed.Count == 0 && pending.Length == 0);
    }

    private static PlatformModuleOperationEvidence NormalizeEvidence(
        PlatformModuleOperationEvidence? item,
        string moduleName,
        string operation,
        PlatformModuleScope scope,
        string idempotencyKey)
    {
        if (item is null
            || item.ModuleName != moduleName
            || item.Operation != operation
            || item.Scope != scope
            || item.IdempotencyKey != idempotencyKey)
        {
            return new PlatformModuleOperationEvidence(
                moduleName,
                operation,
                scope,
                idempotencyKey,
                false,
                0,
                "invalid_module_evidence",
                "Module hook returned invalid or mismatched evidence.");
        }

        if (item.RecordsProcessed < 0)
        {
            return item with
            {
                Succeeded = false,
                FailureCode = "invalid_module_evidence",
                FailureMessage = "Module hook returned a negative record count.",
            };
        }

        return item;
    }
}
