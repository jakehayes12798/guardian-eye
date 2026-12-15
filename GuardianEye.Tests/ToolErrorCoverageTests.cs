using System.Reflection;
using GuardianEye.Core.Tools;
using GuardianEye.Gateway;
using GuardianEye.Lens.Bills.Tools;
using GuardianEye.Lens.Finance.Tools;
using GuardianEye.Lens.Health.Tools;
using GuardianEye.Lens.Media.Tools;
using GuardianEye.Lens.Pets.Tools;
using ModelContextProtocol.Server;

namespace GuardianEye.Tests;

/// <summary>
/// The MCP library hides the message of every exception except <c>McpException</c>, so a tool that does not run its work through
/// <see cref="ToolErrors">ToolErrors</see> gives a remote assistant only "An error occurred invoking". This guard fails when a tool in the
/// Pets, Finance, Bills, Health or Media Lens, or in the Gateway itself, skips the wrapper, including a tool added later. Pure, no database.
/// </summary>
public class ToolErrorCoverageTests
{
    [Fact]
    public void Every_tool_method_runs_its_work_through_the_shared_error_wrapper()
    {
        var tools = new[]
        {
            typeof(PetsTools).Assembly,
            typeof(FinanceTools).Assembly,
            typeof(BillsTool).Assembly,
            typeof(HealthTools).Assembly,
            typeof(MediaTools).Assembly,
            typeof(VersionTools).Assembly,
        }
            .SelectMany(a => a.GetTypes())
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(t =>
                t.GetMethods(
                    BindingFlags.Public
                        | BindingFlags.NonPublic
                        | BindingFlags.Instance
                        | BindingFlags.Static
                        | BindingFlags.DeclaredOnly
                )
            )
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(tools);
        var bypassing = tools
            .Where(m => !CallsToolErrors(m))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .ToList();

        Assert.True(
            bypassing.Count == 0,
            "These tools do not run their work through ToolErrors.RunAsync, so a failure reaches a remote assistant only as "
                + "\"An error occurred invoking\". Wrap each body in ToolErrors.RunAsync(\"tool_name\", ...): "
                + string.Join(", ", bypassing)
        );
    }

    // A tool body wrapped in ToolErrors.RunAsync compiles to a plain method that calls it, so the IL holds a 'call' to it.
    private static bool CallsToolErrors(MethodInfo method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        for (var i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != 0x28 && il[i] != 0x6F)
                continue;
            try
            {
                var target = method.Module.ResolveMethod(
                    BitConverter.ToInt32(il, i + 1),
                    method.DeclaringType!.IsGenericType
                        ? method.DeclaringType.GetGenericArguments()
                        : null,
                    null
                );
                if (target?.DeclaringType == typeof(ToolErrors) && target.Name == "RunAsync")
                    return true;
            }
            catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
            {
                // Not a method token: the byte only looked like a call opcode.
            }
        }
        return false;
    }
}
