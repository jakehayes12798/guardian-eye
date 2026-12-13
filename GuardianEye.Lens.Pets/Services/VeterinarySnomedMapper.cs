namespace GuardianEye.Lens.Pets.Services;

/// <summary>Maps a small set of verified veterinary species and breed terms to SNOMED CT codes.</summary>
public static class VeterinarySnomedMapper
{
    /// <summary>The VetSCT browser release used to verify these mappings.</summary>
    public const string TerminologyRelease = "2026-09-30";

    private sealed record Mapping(string Code, string Display);

    private static readonly Dictionary<string, Mapping> Species = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["Cat"] = new("448169003", "Felis catus"),
        ["Domestic cat"] = new("448169003", "Felis catus"),
        ["Felis catus"] = new("448169003", "Felis catus"),
        ["Dog"] = new("30741000009108", "Dog"),
        ["Rabbit"] = new("88818001", "Rabbit"),
    };

    private static readonly Dictionary<string, Mapping> Breeds = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["Domestic shorthaired cat"] = new("15020009", "Domestic shorthaired cat"),
        ["Siamese cat"] = new("65694005", "Siamese cat"),
        ["Labrador retriever"] = new("62137007", "Labrador retriever"),
        ["Golden retriever"] = new("58108001", "Golden retriever"),
        ["Beagle, Standard"] = new("132475005", "Beagle, Standard dog breed"),
        ["Beagle, Standard dog breed"] = new("132475005", "Beagle, Standard dog breed"),
    };

    /// <summary>Gets the verified SNOMED CT code for an exact supported species term.</summary>
    /// <param name="species">The originally entered species display.</param>
    /// <returns>The code when the term has one verified mapping; otherwise <see langword="null"/>.</returns>
    public static string? GetSpeciesCode(string? species) => GetCode(Species, species);

    /// <summary>Gets the verified SNOMED CT code for an exact supported breed term.</summary>
    /// <param name="breed">The originally entered breed display.</param>
    /// <returns>The code when the term has one verified mapping; otherwise <see langword="null"/>.</returns>
    public static string? GetBreedCode(string? breed) => GetCode(Breeds, breed);

    /// <summary>Gets the preferred display for a supported SNOMED CT species code.</summary>
    /// <param name="code">A SNOMED CT code.</param>
    /// <returns>The verified preferred display when supported; otherwise <see langword="null"/>.</returns>
    public static string? GetSpeciesDisplay(string? code) => GetDisplay(Species, code);

    /// <summary>Gets the preferred display for a supported SNOMED CT breed code.</summary>
    /// <param name="code">A SNOMED CT code.</param>
    /// <returns>The verified preferred display when supported; otherwise <see langword="null"/>.</returns>
    public static string? GetBreedDisplay(string? code) => GetDisplay(Breeds, code);

    private static string? GetCode(Dictionary<string, Mapping> mappings, string? display) =>
        !string.IsNullOrWhiteSpace(display) && mappings.TryGetValue(display.Trim(), out var mapping)
            ? mapping.Code
            : null;

    private static string? GetDisplay(Dictionary<string, Mapping> mappings, string? code) =>
        mappings.Values.FirstOrDefault(mapping => mapping.Code == code)?.Display;
}
