using System.ComponentModel;
using Glasswork.Core.Services;
using ModelContextProtocol.Server;

namespace Glasswork.Mcp;

[McpServerResourceType]
public sealed class AgentGuidanceResources
{
    [McpServerResource(UriTemplate = "glasswork://guidance/manifest", Name = "Glasswork guidance manifest", MimeType = "application/json")]
    [Description("Version and resource names for the guidance packaged with this Glasswork MCP server.")]
    public static string Manifest() =>
        AgentGuideCatalog.CreateManifest("glasswork-mcp", McpBuildIdentity.Current);

    [McpServerResource(UriTemplate = "glasswork://guidance/bootstrap", Name = "Glasswork agent bootstrap", MimeType = "text/markdown")]
    [Description("Compact Glasswork agent bootstrap and transport-selection guidance.")]
    public static string Bootstrap() =>
        AgentGuideCatalog.Read("bootstrap")!;

    [McpServerResource(UriTemplate = "glasswork://guidance/task-read-update", Name = "Read a Task and update Notes", MimeType = "text/markdown")]
    [Description("Version-matched instructions for the supported Task-read and guarded Notes-update operations.")]
    public static string TaskReadUpdate() =>
        AgentGuideCatalog.Read("task-read-update")!;

    [McpServerResource(UriTemplate = "glasswork://guidance/task-start-resume", Name = "Start or resume Task work", MimeType = "text/markdown")]
    [Description("Version-matched instructions for Task discovery, context, and guarded start/resume progress operations.")]
    public static string TaskStartResume() =>
        AgentGuideCatalog.Read("task-start-resume")!;

    [McpServerResource(UriTemplate = "glasswork://guidance/wrap-up", Name = "Wrap up Task work", MimeType = "text/markdown")]
    [Description("Version-matched instructions for preserving progress, producing Artifacts, parking work, and explicitly completing eligible Tasks.")]
    public static string WrapUp() =>
        AgentGuideCatalog.Read("wrap-up")!;

    [McpServerResource(UriTemplate = "glasswork://guidance/sprint-import", Name = "Import and reconcile a sprint", MimeType = "text/markdown")]
    [Description("Version-matched instructions for guarded Task operations used by the sprint-import workflow.")]
    public static string SprintImport() =>
        AgentGuideCatalog.Read("sprint-import")!;

    [McpServerResource(UriTemplate = "glasswork://guidance/plan-my-day", Name = "Plan My Day", MimeType = "text/markdown")]
    [Description("Version-matched planning workflow using bounded Task evidence and guarded My Day operations.")]
    public static string PlanMyDay() =>
        AgentGuideCatalog.Read("plan-my-day")!;
}
