namespace GuardianEye.Core.Auditing;

/// <summary>Ambient identity for one write operation; local stdio calls receive a local identity by default.</summary>
public static class AuditContext
{
    public sealed record Identity(string Actor, string Origin, string RequestId);

    private static readonly AsyncLocal<Identity?> Ambient = new();

    public static Identity Current =>
        Ambient.Value ?? new Identity("local", "local", Guid.NewGuid().ToString("N"));

    public static IDisposable Begin(string actor, string origin, string requestId)
    {
        var previous = Ambient.Value;
        Ambient.Value = new Identity(actor, origin, requestId);
        return new Scope(() => Ambient.Value = previous);
    }

    private sealed class Scope(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
