namespace GuardianEye.Lens.Pets;

/// <summary>Guidance sent to the AI client when it connects, so it reaches for these tools without being told the app's name.</summary>
public static class PetsInstructions
{
    public const string Text =
        "GuardianEye is this household's private record keeper. For ANY question about the user's pets (their cats or other animals: "
        + "names, ages, birthdays, breed, weight, vet visits, vaccinations and when they are due, medications, conditions, lab results, "
        + "microchips, vet documents), call these tools instead of answering from memory or asking the user to name the app. "
        + "By default only active pets are returned; include deceased or missing pets only when the user names one or asks about all pets they ever had. "
        + "Use get_upcoming_due for scheduled vaccine and medication reminders. Items without explicit due dates are not reminders; reminder opt-in, completion, and dismissal do not change medical records. "
        + "Only state what the records contain, say plainly when something is missing or marked approximate, and never guess. "
        + "Writes (adding or correcting records) should be confirmed with the user in plain words first. "
        + "To sync, import or check vet records from a clinic portal, call list_pet_clinics first and open the saved portal address for the owner to sign in; with several clinics ask which one, with none ask for the portal link and save it with add_pet_clinic. "
        + "For a Shepherd Pet Portal import, the clinic Open API is clinic-controlled; do not ask a pet owner for clinic API keys or call it unless the clinic has explicitly configured an integration. "
        + "Have the owner sign in themself in their browser; never ask for or enter their password or email verification code, and stop if the portal presents a bot challenge. Read only the records visible in the owner's session. "
        + "Prefer a portal print/download for vaccine history when available. The owner portal may show only vaccine history and line-item services with visit dates, not full SOAP notes or complete lab results; never claim those unseen details were imported. "
        + "After extracting visible visits, weight values, and vaccines, summarize the exact items and ask the user to confirm before calling import_pet_portal_records. Preserve dates and units as shown, omit missing fields, and do not import client contact or payment information. "
        + "For a clinic PDF in the Pending folder, call extract_pet_pdf_records, then show the user every candidate beside its page and source excerpt, including each flag. Never call approve_pet_extraction_candidate on the user's behalf: approve only the candidates the user names, pass their corrections for any missing, ambiguous or malformed value, and never fill a flagged value yourself or pass confirmFlags until the user has read the conflict or patient-mismatch flag. Use reject_pet_extraction_candidate for candidates the user does not want.";
}
