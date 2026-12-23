using System;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Glasswork.Core.Host;

public static class HostProtocol
{
    public const int Major = 1;
    public const int Minor = 3;
    public const string CapabilityMyDayRead = "my-day.read";
    public const string CapabilityTaskDetailRead = "task-detail.read";
    public const string CapabilitySubtaskComplete = "subtask.complete";
    public const string CapabilityDrain = "host.drain";

    public static readonly JsonSerializerOptions Json = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return options;
    }
}

/// <summary>
/// Where one host lives: a named pipe unique to the signed-in Windows user, the Vault and the
/// UI state file. The same triple always yields the same name, so concurrent starts converge.
/// </summary>
public sealed record HostEndpoint(string VaultRoot, string UiStatePath)
{
    public string PipeName
    {
        get
        {
            var user = OperatingSystem.IsWindows()
                ? WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName
                : Environment.UserName;
            var key = string.Join(
                '\n',
                user,
                System.IO.Path.GetFullPath(VaultRoot).TrimEnd('\\', '/').ToLowerInvariant(),
                System.IO.Path.GetFullPath(UiStatePath).ToLowerInvariant());
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant();
            return $"glasswork-host-{hash}";
        }
    }
}
