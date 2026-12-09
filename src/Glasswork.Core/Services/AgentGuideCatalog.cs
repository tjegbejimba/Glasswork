using System.Text.Json;

namespace Glasswork.Core.Services;

public static class AgentGuideCatalog
{
    private const string ResourcePrefix = "Glasswork.Core.AgentGuidance.";
    private static readonly string[] GuideNames = ["bootstrap", "task-read-update", "task-start-resume", "wrap-up", "sprint-import", "plan-my-day"];

    public static IReadOnlyList<string> Guides => GuideNames;

    public static string CreateManifest(string provider, string version) =>
        JsonSerializer.Serialize(new
        {
            provider,
            version,
            guides = GuideNames,
        });

    public static string? Read(string name)
    {
        if (!GuideNames.Contains(name, StringComparer.Ordinal))
            return null;

        var resourceName = ResourcePrefix + name + ".md";
        using var stream = typeof(AgentGuideCatalog).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
            throw new InvalidOperationException($"Packaged guidance resource '{resourceName}' is missing.");

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
