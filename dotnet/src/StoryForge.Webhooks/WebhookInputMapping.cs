using System.Text;
using System.Text.Json;

namespace StoryForge.Webhooks;

/// <summary>One declared input of the target published workflow version.</summary>
public sealed record WebhookWorkflowInput(string Name, bool Required);

public sealed record WebhookMappingRule(string From, string? Path, JsonElement? Constant);

/// <summary>
/// Closed inbound input mapping grammar: one JSON Pointer read from the
/// request body or one bounded scalar constant per declared workflow input.
/// No expressions, templates, headers, URLs, secrets or defaults exist.
/// </summary>
public static class WebhookInputMapping
{
    public static string ValidateAndNormalize(
        string? mappingJson,
        IReadOnlyCollection<WebhookWorkflowInput> declaredInputs)
    {
        ArgumentNullException.ThrowIfNull(declaredInputs);
        if (string.IsNullOrWhiteSpace(mappingJson))
        {
            throw new WebhookValidationException("inputMapping is required.");
        }

        if (Encoding.UTF8.GetByteCount(mappingJson) > WebhookLimits.MaxMappingBytes)
        {
            throw new WebhookValidationException(
                $"inputMapping must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(mappingJson);
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("inputMapping must be valid JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException("inputMapping must be a JSON object.");
            }

            var rootProperties = root.EnumerateObject().ToArray();
            if (rootProperties.Length != 1
                || rootProperties[0].Name != "inputs"
                || rootProperties[0].Value.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException(
                    "inputMapping must contain only the 'inputs' object.");
            }

            var declared = declaredInputs.ToDictionary(
                input => input.Name,
                input => input.Required,
                StringComparer.Ordinal);
            var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in rootProperties[0].Value.EnumerateObject())
            {
                if (!declared.ContainsKey(property.Name))
                {
                    throw new WebhookValidationException(
                        $"inputMapping names undeclared input '{property.Name}'.");
                }

                if (mapped.ContainsKey(property.Name))
                {
                    throw new WebhookValidationException(
                        $"inputMapping repeats input '{property.Name}'.");
                }

                mapped[property.Name] = NormalizeRule(property.Value).GetRawText();
            }

            foreach (var input in declaredInputs)
            {
                if (input.Required && !mapped.ContainsKey(input.Name))
                {
                    throw new WebhookValidationException(
                        $"Required workflow input '{input.Name}' needs a mapping.");
                }
            }

            var builder = new StringBuilder();
            builder.Append("{\"inputs\":{");
            var first = true;
            foreach (var name in mapped.Keys.OrderBy(value => value, StringComparer.Ordinal))
            {
                if (!first)
                {
                    builder.Append(',');
                }

                first = false;
                builder.Append(JsonSerializer.Serialize(name));
                builder.Append(':');
                builder.Append(mapped[name]);
            }

            builder.Append("}}");
            var normalized = builder.ToString();
            if (Encoding.UTF8.GetByteCount(normalized) > WebhookLimits.MaxMappingBytes)
            {
                throw new WebhookValidationException(
                    $"inputMapping must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
            }

            return normalized;
        }
    }

    public static IReadOnlyDictionary<string, WebhookMappingRule> Parse(string mappingJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mappingJson);
        using var document = JsonDocument.Parse(mappingJson);
        var result = new Dictionary<string, WebhookMappingRule>(StringComparer.Ordinal);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("inputs", out var inputs)
            || inputs.ValueKind != JsonValueKind.Object)
        {
            throw new WebhookValidationException(
                "inputMapping must contain only the 'inputs' object.");
        }

        foreach (var property in inputs.EnumerateObject())
        {
            result[property.Name] = ParseRule(property.Value).rule;
        }

        return result;
    }

    /// <summary>
    /// Applies the closed mapping to one parsed JSON object body. Missing or
    /// null values reject required inputs and omit optional inputs. The result
    /// is a JSON object of workflow input values capped at 16,384 UTF-8 bytes;
    /// type validation against workflow models stays with the caller.
    /// </summary>
    public static string Apply(
        string mappingJson,
        JsonElement body,
        IReadOnlyCollection<WebhookWorkflowInput> declaredInputs)
    {
        ArgumentNullException.ThrowIfNull(declaredInputs);
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new WebhookValidationException("The request body must be a JSON object.");
        }

        var rules = Parse(mappingJson);
        var declared = declaredInputs.ToDictionary(
            input => input.Name,
            input => input.Required,
            StringComparer.Ordinal);
        foreach (var name in rules.Keys)
        {
            if (!declared.ContainsKey(name))
            {
                throw new WebhookValidationException(
                    $"inputMapping names undeclared input '{name}'.");
            }
        }

        foreach (var (name, required) in declared)
        {
            if (required && !rules.ContainsKey(name))
            {
                throw new WebhookValidationException(
                    $"Required workflow input '{name}' is not mapped.");
            }
        }

        var builder = new StringBuilder();
        builder.Append('{');
        var first = true;
        foreach (var name in rules.Keys.OrderBy(value => value, StringComparer.Ordinal))
        {
            var rule = rules[name];
            JsonElement? value = null;
            if (rule.From == "constant")
            {
                value = rule.Constant;
            }
            else
            {
                value = ResolvePointer(body, rule.Path!);
            }

            if (value is null || value.Value.ValueKind is JsonValueKind.Null
                or JsonValueKind.Undefined)
            {
                if (declared[name])
                {
                    throw new WebhookValidationException(
                        $"Required workflow input '{name}' is missing.");
                }

                continue;
            }

            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            builder.Append(JsonSerializer.Serialize(name));
            builder.Append(':');
            builder.Append(value.Value.GetRawText());
        }

        builder.Append('}');
        var mapped = builder.ToString();
        if (Encoding.UTF8.GetByteCount(mapped) > WebhookLimits.MaxMappingBytes)
        {
            throw new WebhookValidationException(
                $"Mapped inputs must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
        }

        return mapped;
    }

    private static JsonElement? ResolvePointer(JsonElement root, string pointer)
    {
        ValidatePointer(pointer);
        var current = root;
        foreach (var rawSegment in pointer[1..].Split('/'))
        {
            var segment = rawSegment.Replace("~1", "/", StringComparison.Ordinal)
                .Replace("~0", "~", StringComparison.Ordinal);
            if (current.ValueKind == JsonValueKind.Object)
            {
                if (!current.TryGetProperty(segment, out var child))
                {
                    return null;
                }

                current = child;
                continue;
            }

            if (current.ValueKind == JsonValueKind.Array)
            {
                if (!IsArrayIndex(segment)
                    || !int.TryParse(
                        segment,
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var index)
                    || index < 0
                    || index >= current.GetArrayLength())
                {
                    return null;
                }

                current = current[index];
                continue;
            }

            return null;
        }

        return current;
    }

    private static bool IsArrayIndex(string segment)
    {
        if (segment.Length == 0 || (segment.Length > 1 && segment[0] == '0'))
        {
            return false;
        }

        return segment.All(char.IsAsciiDigit);
    }

    private static JsonElement NormalizeRule(JsonElement value)
    {
        var (rule, normalized) = ParseRule(value);
        using var _ = normalized;
        return normalized.RootElement.Clone();
    }

    private static (WebhookMappingRule rule, JsonDocument normalized) ParseRule(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new WebhookValidationException(
                "Each input mapping must be a JSON object.");
        }

        var properties = value.EnumerateObject().ToArray();
        if (!value.TryGetProperty("from", out var fromElement)
            || fromElement.ValueKind != JsonValueKind.String)
        {
            throw new WebhookValidationException(
                "Each input mapping needs a string 'from' field.");
        }

        var from = fromElement.GetString();
        if (from == "body")
        {
            if (properties.Length != 2
                || !value.TryGetProperty("path", out var pathElement)
                || pathElement.ValueKind != JsonValueKind.String)
            {
                throw new WebhookValidationException(
                    "A body mapping has only 'from' and 'path'.");
            }

            var path = pathElement.GetString() ?? string.Empty;
            ValidatePointer(path);
            var json = $"{{\"from\":\"body\",\"path\":{JsonSerializer.Serialize(path)}}}";
            var document = JsonDocument.Parse(json);
            return (new WebhookMappingRule("body", path, null), document);
        }

        if (from == "constant")
        {
            if (properties.Length != 2
                || !value.TryGetProperty("value", out var constantElement))
            {
                throw new WebhookValidationException(
                    "A constant mapping has only 'from' and 'value'.");
            }

            var scalar = NormalizeConstant(constantElement);
            var json = $"{{\"from\":\"constant\",\"value\":{scalar.GetRawText()}}}";
            var document = JsonDocument.Parse(json);
            return (
                new WebhookMappingRule("constant", null, scalar.Clone()),
                document);
        }

        throw new WebhookValidationException(
            "Each mapping 'from' must be 'body' or 'constant'.");
    }

    private static void ValidatePointer(string path)
    {
        if (path.Length == 0
            || path.Length > WebhookLimits.MaxPointerLength
            || path[0] != '/')
        {
            throw new WebhookValidationException(
                $"A body mapping path must be a JSON Pointer starting with '/' and at most {WebhookLimits.MaxPointerLength} characters.");
        }

        var segments = path[1..].Split('/');
        if (segments.Length == 0 || segments.Length > WebhookLimits.MaxPointerSegments)
        {
            throw new WebhookValidationException(
                $"A body mapping path must have at most {WebhookLimits.MaxPointerSegments} segments.");
        }

        foreach (var segment in segments)
        {
            if (segment.Length == 0)
            {
                throw new WebhookValidationException(
                    "A body mapping path segment must not be empty.");
            }

            for (var index = 0; index < segment.Length; index++)
            {
                var character = segment[index];
                if (character == '~')
                {
                    if (index + 1 >= segment.Length
                        || segment[index + 1] is not ('0' or '1'))
                    {
                        throw new WebhookValidationException(
                            "A body mapping path has an invalid '~' escape.");
                    }

                    index++;
                }
                else if (char.IsControl(character))
                {
                    throw new WebhookValidationException(
                        "A body mapping path must not contain control characters.");
                }
            }
        }
    }

    private static JsonElement NormalizeConstant(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString() ?? string.Empty;
            if (text.Length > WebhookLimits.MaxConstantStringLength)
            {
                throw new WebhookValidationException(
                    $"A constant string must be at most {WebhookLimits.MaxConstantStringLength} characters.");
            }

            if (text.Any(char.IsControl))
            {
                throw new WebhookValidationException(
                    "A constant string must not contain control characters.");
            }

            using var document = JsonDocument.Parse(JsonSerializer.Serialize(text));
            return document.RootElement.Clone();
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetDouble(out var number) || !double.IsFinite(number))
            {
                throw new WebhookValidationException("A constant number must be finite.");
            }

            using var document = JsonDocument.Parse(value.GetRawText());
            return document.RootElement.Clone();
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            using var document = JsonDocument.Parse(value.GetRawText());
            return document.RootElement.Clone();
        }

        throw new WebhookValidationException(
            "A constant value must be a string, finite number or boolean.");
    }
}
