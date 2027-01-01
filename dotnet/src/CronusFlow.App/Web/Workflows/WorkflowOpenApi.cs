namespace CronusFlow.App.Web.Workflows;

/// <summary>The checked-in application OpenAPI document, embedded in the host.</summary>
internal static class WorkflowOpenApi
{
    public static string Document { get; } = ReadDocument();

    private static string ReadDocument()
    {
        using var stream = typeof(WorkflowOpenApi).Assembly
            .GetManifestResourceStream("CronusFlow.App.openapi.app.json")
            ?? throw new InvalidOperationException(
                "The application OpenAPI document is missing from the host.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
