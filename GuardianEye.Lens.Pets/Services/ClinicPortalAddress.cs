using GuardianEye.Core.Text;
using GuardianEye.Core.Tools;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>Checks the address of a clinic's online pet portal before it is saved, because the owner will later type a password there.</summary>
public static class ClinicPortalAddress
{
    /// <summary>The longest address that is stored.</summary>
    public const int MaxLength = 500;

    /// <summary>The longest clinic name the clinic table can store.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest portal kind the clinic table can store.</summary>
    public const int MaxKindLength = 50;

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
                "The portal address is not a complete web address, so it could not be read as a link (the text is left out of this message in case it holds a password or token). Next step: pass the full link, starting with https://."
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
        var normalized = uri.GetLeftPart(UriPartial.Path);
        if (normalized.Length > MaxLength)
            throw new ToolException(
                $"The portal address becomes {normalized.Length} characters once special characters are encoded; the limit is {MaxLength}. Next step: use a shorter link with plain letters and digits in the path."
            );
        return normalized;
    }

    /// <summary>Trims a portal kind such as "Shepherd" and refuses one the clinic table cannot store.</summary>
    /// <param name="kind">What the caller passed; null or blank means no kind.</param>
    /// <returns>The trimmed kind, or null when there is none.</returns>
    /// <exception cref="ToolException">The kind is longer than <see cref="MaxKindLength">MaxKindLength</see> characters.</exception>
    public static string? NormalizeKind(string? kind)
    {
        var text = kind?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > MaxKindLength)
            throw new ToolException(
                $"The portal kind is {text.Length} characters; the limit is {MaxKindLength}. Next step: use a short label such as Shepherd, or leave it out."
            );
        return text;
    }

    /// <summary>Trims a clinic name and refuses one that is empty, has no letters or digits, or is longer than the clinic table can store.</summary>
    /// <param name="name">What the caller passed.</param>
    /// <returns>The trimmed name.</returns>
    /// <exception cref="ToolException">The name is blank, has no letters or digits, or is longer than 200 characters.</exception>
    public static string NormalizeName(string? name)
    {
        var clean = name?.Trim();
        if (string.IsNullOrEmpty(clean) || NameKey.Normalize(clean).Length == 0)
            throw new ToolException(
                "The clinic name is empty or has no letters or digits. Next step: pass the clinic's name, for example 'Example Veterinary Clinic'."
            );
        if (clean.Length > MaxNameLength)
            throw new ToolException(
                $"The clinic name is {clean.Length} characters; the limit is {MaxNameLength}. Next step: use a shorter name."
            );
        return clean;
    }
}
