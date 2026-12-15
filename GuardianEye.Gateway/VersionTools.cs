using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using GuardianEye.Core.Tools;
using ModelContextProtocol.Server;

namespace GuardianEye.Gateway;

/// <summary>One part of GuardianEye and the build it is running.</summary>
public sealed record ComponentVersion(string Component, string Version);

[McpServerToolType]
public sealed class VersionTools(IReadOnlyList<ComponentVersion> components)
{
    [
        McpServerTool(Name = "get_guardianeye_version", ReadOnly = true),
        Description(
            "Reports which build of GuardianEye is running: the gateway and each enabled Lens (pets, health, finance, and media when enabled), as release versions like v2026.12.08, with a suffix when it is newer than that release. Use this when something looks broken or the user asks what version this is, and include the answer in any bug report."
        )
    ]
    public Task<string> GetVersion() =>
        ToolErrors.RunAsync("get_guardianeye_version", () =>
            Task.FromResult(
                JsonSerializer.Serialize(
                    new
                    {
                        components = components.Select(c => new
                        {
                            component = c.Component,
                            version = c.Version,
                        }),
                        runtime = RuntimeInformation.FrameworkDescription,
                        note = "A version like v2026.12.08-3-g1a2b3c4 means 3 changes after release v2026.12.08, at commit 1a2b3c4. A -dirty suffix means it was built with uncommitted changes.",
                    }
                )
            )
        );
}
