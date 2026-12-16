using GuardianEye.Core.Tools;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>Checks the address of a clinic's online pet portal before it is saved, because the owner will later type a password there.</summary>
public static class ClinicPortalAddress
{
    /// <summary>The longest address that is stored.</summary>
    public const int MaxLength = 500;

    /// <summary>Validates an address and returns it in its standard form.</summary>
    /// <param name="address">The address the caller supplied.</param>
    /// <returns>The standard form of the address: https, lower-case host, no trailing space.</returns>
    /// <exception cref="ToolException">The address is empty, not https, carries a login, query or fragment, or points at a local or numeric host.</exception>
    public static string Normalize(string? address)
    {
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text))
            throw new ToolException(
                "The portal address is empty. Next step: pass the clinic's portal link, for example https://portal.example.org/example-clinic."
            );
        if (text.Length > MaxLength)
            throw new ToolException(
                $"The portal address is {text.Length} characters; the limit is {MaxLength}. Next step: use the plain portal link without extra parameters."
            );
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            throw new ToolException(
                $"'{Shorten(text)}' is not a complete web address. Next step: pass the full link, starting with https://."
            );
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new ToolException(
                $"The portal address uses '{uri.Scheme}', but only https addresses are accepted because the owner signs in there. Next step: use the https:// form of the link."
            );
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new ToolException(
                "The portal address contains a user name or password before the host. Next step: remove it; GuardianEye never stores a login and the owner signs in themself."
            );
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ToolException(
                "The portal address contains a query string or fragment, which can carry a one-time token. Next step: use the plain link without anything after the path."
            );
        if (uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.'))
            throw new ToolException(
                $"The portal host '{uri.Host}' is not a public website name. Next step: use the clinic's portal link, which has a name like portal.example.org."
            );
        return uri.GetLeftPart(UriPartial.Path);
    }

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..60] + "...";
}
