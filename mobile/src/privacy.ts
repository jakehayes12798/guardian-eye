export async function enforcePrivacy(
  protect: () => Promise<void>,
): Promise<"ready" | "blocked"> {
  try {
    await protect();
    return "ready";
  } catch {
    return "blocked";
  }
}
