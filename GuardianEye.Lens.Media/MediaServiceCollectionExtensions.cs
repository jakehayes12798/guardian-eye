using GuardianEye.Lens.Media.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Lens.Media;

public static class MediaServiceCollectionExtensions
{
    public static bool AddMediaLens(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("GuardianEye:Media:Immich");
        var baseUrl = section["BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
            return false;
        if (
            !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
        )
            throw new InvalidOperationException(
                "Set GuardianEye:Media:Immich:BaseUrl to the private Immich server URL."
            );

        var users = section
            .GetSection("Users")
            .GetChildren()
            .Select(user => new ImmichUserCredential(user["Login"] ?? "", user["ApiKey"] ?? ""))
            .Where(user => user.Login.Length > 0 && user.ApiKey.Length > 0)
            .ToArray();

        if (users.Length == 0)
            throw new InvalidOperationException(
                "Configure at least one GuardianEye:Media:Immich:Users entry with Login and ApiKey."
            );
        if (
            users.Select(user => user.Login).Distinct(StringComparer.Ordinal).Count()
            != users.Length
        )
            throw new InvalidOperationException(
                "GuardianEye:Media:Immich:Users contains duplicate Login entries."
            );

        uri = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        services.AddSingleton(new ImmichSettings(uri, users));
        services.AddHttpClient<ImmichClient>();
        return true;
    }
}
