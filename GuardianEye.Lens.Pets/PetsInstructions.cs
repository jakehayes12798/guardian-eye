namespace GuardianEye.Lens.Pets;

/// <summary>Guidance sent to the AI client when it connects, so it reaches for these tools without being told the app's name.</summary>
public static class PetsInstructions
{
    public const string Text =
        "GuardianEye is this household's private record keeper. For ANY question about the user's pets (their cats or other animals: " +
        "names, ages, birthdays, breed, weight, vet visits, vaccinations and when they are due, medications, conditions, lab results, " +
        "microchips, vet documents), call these tools instead of answering from memory or asking the user to name the app. " +
        "By default only active pets are returned; include deceased or missing pets only when the user names one or asks about all pets they ever had. " +
        "Only state what the records contain, say plainly when something is missing or marked approximate, and never guess. " +
        "Writes (adding or correcting records) should be confirmed with the user in plain words first.";
}
