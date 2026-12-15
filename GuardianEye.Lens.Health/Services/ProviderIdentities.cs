namespace GuardianEye.Lens.Health.Services;

/// <summary>
/// The identities other tables derive from a provider's id. Reminders and fact claims both embed the provider id,
/// so every builder and the provider merge share these formats: a merge that moves records between providers must
/// rewrite exactly what the importer and reminder tools write, and no more.
/// </summary>
public static class ProviderIdentities
{
    /// <summary>The source kinds a Health claim source identity can start with.</summary>
    public static readonly IReadOnlyList<string> ClaimSourceKinds = ["portal", "document", "user"];

    /// <summary>Builds the start of every reminder event key for one person's records held by one provider.</summary>
    /// <param name="subjectId">The person the records belong to.</param>
    /// <param name="providerId">The provider that holds the records.</param>
    /// <returns>The key prefix, ending with the separator that precedes the resource type.</returns>
    public static string ReminderKeyPrefix(Guid subjectId, Guid providerId) =>
        $"health-resource:{subjectId:N}:{providerId:N}:";

    /// <summary>Builds the start of every claim source identity for records one provider supplied by one source kind.</summary>
    /// <param name="sourceKind">The claim's source kind: portal, document or user.</param>
    /// <param name="providerId">The provider that supplied the records.</param>
    /// <returns>The source prefix, ending with the separator that precedes the FHIR id.</returns>
    public static string ClaimSourcePrefix(string sourceKind, Guid providerId) =>
        $"{sourceKind}:{providerId}:";

    /// <summary>Builds the claim source identity for one record a provider supplied.</summary>
    /// <param name="sourceKind">The claim's source kind: portal, document or user.</param>
    /// <param name="providerId">The provider that supplied the record.</param>
    /// <param name="fhirId">The record's FHIR id.</param>
    /// <returns>The identity the importer stores as the claim's source.</returns>
    public static string ClaimSource(string sourceKind, Guid providerId, string fhirId) =>
        ClaimSourcePrefix(sourceKind, providerId) + fhirId;
}
