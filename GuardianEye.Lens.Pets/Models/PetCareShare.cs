namespace GuardianEye.Lens.Pets.Models;

internal sealed class PetCareShare
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid CreatedBy { get; set; }
    public Guid[] PetIds { get; set; } = [];
    public string CredentialHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
