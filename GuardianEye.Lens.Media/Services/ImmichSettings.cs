namespace GuardianEye.Lens.Media.Services;

public sealed record ImmichUserCredential(string Login, string ApiKey);

public sealed record ImmichSettings(Uri BaseUrl, IReadOnlyList<ImmichUserCredential> Users);
