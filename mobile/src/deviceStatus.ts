import { safeErrorCode } from "./session.ts";

export async function inspectCapabilities(
  adapter: { inspect: () => Promise<CapabilityState> } | null,
  report: (stage: string, code: string) => void,
) {
  if (!adapter)
    return [
      "The Android capability module is missing. Install the native GuardianEye build and reopen Household.",
    ];
  try {
    return describe(await adapter.inspect());
  } catch (error) {
    const code = safeErrorCode(error);
    report("capability-inspection", code);
    return [
      "Android could not inspect permission status (" +
        code +
        "). Check phone permissions again. If it repeats, check the device log for capability-inspection.",
    ];
  }
}

export type CapabilityState = {
  health: "available" | "update" | "unavailable";
  notifications: boolean;
};
export function describe(state: CapabilityState) {
  return [
    state.health === "available"
      ? "Health Connect available. No data types selected."
      : state.health === "update"
        ? "Health Connect needs an update before Android can report it as available."
        : "Health Connect unavailable on this device.",
    "Usage Access is not configured in this build. No app activity is collected.",
    state.notifications
      ? "Android notifications are allowed for GuardianEye."
      : "Android notifications are off for GuardianEye.",
  ];
}
