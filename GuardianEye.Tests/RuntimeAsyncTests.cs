using System.Reflection;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Gateway;
using GuardianEye.Lens.Bills.Tools;
using GuardianEye.Lens.Finance.Tools;
using GuardianEye.Lens.Health.Tools;
using GuardianEye.Lens.Media.Tools;
using GuardianEye.Lens.Pets.Tools;

namespace GuardianEye.Tests;

/// <summary>
/// The solution compiles with runtime-native async (<c>runtime-async=on</c>, set once in <c>Directory.Build.props</c>) so a debugger,
/// profiler or stack dump sees an async method's own frames instead of compiler-generated state-machine frames. A project that
/// overrides <c>Features</c>, or an edit that removes the shared setting, would turn it off without any build error, so this guard
/// fails when a shipped assembly contains no method the compiler marked as runtime-async. Pure, no database.
/// </summary>
public class RuntimeAsyncTests
{
    // MethodImplOptions.Async (0x2000): the compiler sets it on every method it compiled with runtime-async.
    private const MethodImplAttributes Async = (MethodImplAttributes)0x2000;

    [Fact]
    public void Every_shipped_assembly_is_compiled_with_runtime_async()
    {
        var shipped = new[]
        {
            typeof(ToolErrors).Assembly,
            typeof(CareReminderService).Assembly,
            typeof(PetsTools).Assembly,
            typeof(FinanceTools).Assembly,
            typeof(BillsTool).Assembly,
            typeof(HealthTools).Assembly,
            typeof(MediaTools).Assembly,
            typeof(VersionTools).Assembly,
        };
        const BindingFlags all =
            BindingFlags.Public
            | BindingFlags.NonPublic
            | BindingFlags.Instance
            | BindingFlags.Static
            | BindingFlags.DeclaredOnly;

        var withoutRuntimeAsync = shipped
            .Where(assembly =>
                !assembly
                    .GetTypes()
                    .SelectMany(type => type.GetMethods(all))
                    .Any(method => (method.MethodImplementationFlags & Async) != 0)
            )
            .Select(assembly => assembly.GetName().Name)
            .ToList();

        Assert.True(
            withoutRuntimeAsync.Count == 0,
            "These assemblies contain no runtime-async method, so runtime-async is off for them: "
                + string.Join(", ", withoutRuntimeAsync)
                + ". Next step: check that Directory.Build.props sets <Features>$(Features);runtime-async=on</Features> and that the "
                + "project does not set UseRuntimeAsync to false or overwrite Features."
        );
    }
}
