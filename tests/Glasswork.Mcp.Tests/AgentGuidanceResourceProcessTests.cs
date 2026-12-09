using System.Diagnostics;
using System.Text.Json;

namespace Glasswork.Mcp.Tests;

[TestClass]
public sealed class AgentGuidanceResourceProcessTests
{
    [TestMethod]
    public async Task McpOnlyHostCanListAndReadPackagedGuidanceWithoutShellCommands()
    {
        var repoRoot = FindRepositoryRoot();
        var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        var serverPath = Path.Combine(repoRoot, "src", "Glasswork.Mcp", "bin", configuration, "net10.0", "Glasswork.Mcp.dll");
        Assert.IsTrue(File.Exists(serverPath), $"MCP server assembly was not built: {serverPath}");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(serverPath);
        startInfo.Environment.Remove("GLASSWORK_VAULT");
        startInfo.Environment["LOCALAPPDATA"] = Path.Combine(repoRoot, ".artifacts", "mcp-guidance-tests");
        startInfo.Environment["USERPROFILE"] = Path.Combine(repoRoot, ".artifacts", "mcp-guidance-tests");
        startInfo.Environment["HOME"] = Path.Combine(repoRoot, ".artifacts", "mcp-guidance-tests");
        startInfo.Environment["XDG_DATA_HOME"] = Path.Combine(repoRoot, ".artifacts", "mcp-guidance-tests", "data");

        using var process = Process.Start(startInfo)!;
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await SendRequestAsync(process, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"guidance-test\",\"version\":\"1\"}}}");
            using var initialized = await ReadResponseAsync(process);
            Assert.AreEqual(1, initialized.RootElement.GetProperty("id").GetInt32());
            var serverVersion = initialized.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("version").GetString();

            await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            await process.StandardInput.FlushAsync();
            await SendRequestAsync(process, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"resources/list\",\"params\":{}}");
            using var listed = await ReadResponseAsync(process);
            var resources = listed.RootElement.GetProperty("result").GetProperty("resources")
                .EnumerateArray()
                .Select(resource => resource.GetProperty("uri").GetString())
                .ToArray();
            CollectionAssert.IsSubsetOf(
                new[]
                {
                    "glasswork://guidance/manifest",
                    "glasswork://guidance/bootstrap",
                    "glasswork://guidance/task-read-update",
                    "glasswork://guidance/task-start-resume",
                    "glasswork://guidance/wrap-up",
                    "glasswork://guidance/sprint-import",
                    "glasswork://guidance/plan-my-day",
                },
                resources);

            var bootstrap = await ReadResourceAsync(process, 3, "glasswork://guidance/bootstrap");
            StringAssert.Contains(bootstrap, "Prefer the installed `glasswork` CLI");
            StringAssert.Contains(bootstrap, "glasswork task read");
            StringAssert.Contains(bootstrap, "glasswork://guidance/sprint-import");
            StringAssert.Contains(bootstrap, "glasswork://guidance/wrap-up");
            var taskGuide = await ReadResourceAsync(process, 4, "glasswork://guidance/task-read-update");
            StringAssert.Contains(taskGuide, "resource-revision");
            StringAssert.Contains(taskGuide, "--mutation-id");
            var sprintGuide = await ReadResourceAsync(process, 5, "glasswork://guidance/sprint-import");
            StringAssert.Contains(sprintGuide, "primary ADO identity");
            StringAssert.Contains(sprintGuide, "AUTHORIZED_AUTONOMOUS_RECONCILIATION");
            StringAssert.Contains(sprintGuide, "repeat imports");
            Assert.IsFalse(sprintGuide.Contains("edit the frontmatter", StringComparison.OrdinalIgnoreCase));
            var startResumeGuide = await ReadResourceAsync(process, 6, "glasswork://guidance/task-start-resume");
            StringAssert.Contains(startResumeGuide, "glasswork task context");
            StringAssert.Contains(startResumeGuide, "Resuming does not recreate completed Subtasks");
            var wrapUpGuide = await ReadResourceAsync(process, 7, "glasswork://guidance/wrap-up");
            StringAssert.Contains(wrapUpGuide, "does **not** move the Task into `done/`");
            StringAssert.Contains(wrapUpGuide, "Task/Artifact Markdown directly");
            var manifest = await ReadResourceAsync(process, 8, "glasswork://guidance/manifest");
            using var manifestDocument = JsonDocument.Parse(manifest);
            Assert.AreEqual("glasswork-mcp", manifestDocument.RootElement.GetProperty("provider").GetString());
            StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "task-read-update");
            StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "task-start-resume");
            StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "wrap-up");
            StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "sprint-import");
            StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "plan-my-day");
            Assert.IsTrue(
                manifestDocument.RootElement.GetProperty("version").GetString()!.StartsWith(serverVersion!, StringComparison.Ordinal),
                "The guidance manifest must identify the MCP server build that supplied it.");
            var planningGuide = await ReadResourceAsync(process, 9, "glasswork://guidance/plan-my-day");
            StringAssert.Contains(planningGuide, "Microsoft 365 access remains in the host's existing Work IQ/Microsoft 365 tools");
            StringAssert.Contains(planningGuide, "glasswork task my-day-set");
            StringAssert.Contains(planningGuide, "Guarded autopilot");
        }
        finally
        {
            process.StandardInput.Close();
            if (!process.HasExited)
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        _ = await stderr;
    }

    private static async Task SendRequestAsync(Process process, string request)
    {
        await process.StandardInput.WriteLineAsync(request);
        await process.StandardInput.FlushAsync();
    }

    private static async Task<JsonDocument> ReadResponseAsync(Process process)
    {
        var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsNotNull(line, "MCP server exited before returning a protocol response.");
        return JsonDocument.Parse(line);
    }

    private static async Task<string> ReadResourceAsync(Process process, int id, string uri)
    {
        await SendRequestAsync(
            process,
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id,
                method = "resources/read",
                @params = new { uri },
            }));
        using var response = await ReadResponseAsync(process);
        return response.RootElement.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString()!;
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Glasswork.slnx")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the Glasswork repository root.");
    }
}
