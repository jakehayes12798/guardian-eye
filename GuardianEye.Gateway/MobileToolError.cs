namespace GuardianEye.Gateway;

internal sealed record MobileToolError(string Category, string Reference)
{
    internal static MobileToolError Redact(IEnumerable<string> messages)
    {
        var category = "tool-failure";
        foreach (var text in messages)
        {
            category = text switch
            {
                _ when text.EndsWith("is not a valid yyyy-MM-dd date.", StringComparison.Ordinal) =>
                    "invalid-date",
                _ when text.StartsWith("Not permitted:", StringComparison.Ordinal) => "access",
                _ when text.StartsWith("Invalid argument", StringComparison.OrdinalIgnoreCase) =>
                    "input",
                _ => category,
            };
        }
        return new(category, Guid.NewGuid().ToString("N"));
    }
}
