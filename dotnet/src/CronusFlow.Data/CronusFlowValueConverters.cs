using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CronusFlow.Data;

public static class CronusFlowValueConverters
{
    public static readonly ValueConverter<DateTimeOffset, string> UtcTimestampConverter = new(
        value => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        value => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    public static readonly ValueConverter<DateTimeOffset?, string?> NullableUtcTimestampConverter = new(
        value => value.HasValue
            ? value.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : null,
        value => value == null
            ? null
            : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    public static readonly ValueConverter<JsonDocument, string> JsonDocumentConverter = new(
        value => value.RootElement.GetRawText(),
        value => ParseJsonDocument(value));

    public static readonly ValueConverter<JsonElement, string> JsonElementConverter = new(
        value => value.GetRawText(),
        value => ParseJsonElement(value));

    public static ValueConverter<T, string> CreateJsonConverter<T>() =>
        new(
            value => SerializeJsonValue(value),
            value => DeserializeJsonValue<T>(value));

    private static JsonDocument ParseJsonDocument(string value) => JsonDocument.Parse(value);

    private static JsonElement ParseJsonElement(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private static string SerializeJsonValue<T>(T value) =>
        JsonSerializer.Serialize(value, CronusFlowJson.Options);

    private static T DeserializeJsonValue<T>(string value) =>
        JsonSerializer.Deserialize<T>(value, CronusFlowJson.Options)
            ?? throw new JsonException("A stored JSON value is null.");

    public static class CronusFlowJson
    {
        public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    }

    public static PropertyBuilder<DateTimeOffset> HasUtcTimestampConversion(
        this PropertyBuilder<DateTimeOffset> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasConversion(UtcTimestampConverter);
    }

    public static PropertyBuilder<DateTimeOffset?> HasUtcTimestampConversion(
        this PropertyBuilder<DateTimeOffset?> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasConversion(NullableUtcTimestampConverter);
    }

    public static PropertyBuilder<JsonDocument> HasJsonConversion(
        this PropertyBuilder<JsonDocument> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasConversion(JsonDocumentConverter);
    }

    public static PropertyBuilder<JsonElement> HasJsonConversion(
        this PropertyBuilder<JsonElement> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasConversion(JsonElementConverter);
    }

    public static PropertyBuilder<T> HasJsonConversion<T>(
        this PropertyBuilder<T> property) where T : class
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasConversion(CreateJsonConverter<T>());
    }
}

public static class CronusFlowModelBuilderExtensions
{
    /// <summary>
    /// Applies shared model conventions. Module entity configurations keep ownership
    /// of explicit table and column names. Call this after module configurations.
    /// </summary>
    public static ModelBuilder ApplyCronusFlowConventions(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if ((property.ClrType == typeof(int) || property.ClrType == typeof(long))
                    && (string.Equals(property.Name, "Version", StringComparison.Ordinal)
                        || string.Equals(property.Name, "RowVersion", StringComparison.Ordinal)))
                {
                    property.IsConcurrencyToken = true;
                }

                if (property.ClrType == typeof(DateTimeOffset))
                {
                    property.SetValueConverter(CronusFlowValueConverters.UtcTimestampConverter);
                }
                else if (property.ClrType == typeof(DateTimeOffset?))
                {
                    property.SetValueConverter(CronusFlowValueConverters.NullableUtcTimestampConverter);
                }
                else if (property.ClrType == typeof(JsonDocument))
                {
                    property.SetValueConverter(CronusFlowValueConverters.JsonDocumentConverter);
                }
                else if (property.ClrType == typeof(JsonElement))
                {
                    property.SetValueConverter(CronusFlowValueConverters.JsonElementConverter);
                }
            }
        }

        return modelBuilder;
    }
}
