namespace GuardianEye.Lens.Media;

public static class MediaInstructions
{
    public const string Text =
        "Media tools search only the signed-in person's Immich library and return metadata, never media bytes. " +
        "Use search_media for natural-language photo or video requests, then offer get_media_link so the person can view the result in Immich. " +
        "Do not infer identity from a photo description, search other people's libraries, or create public links. " +
        "A photo sent to an AI for visual analysis leaves the home server; only do that when the user explicitly asks.";
}
