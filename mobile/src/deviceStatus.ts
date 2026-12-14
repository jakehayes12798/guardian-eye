export type CapabilityState = {
  health: "available" | "update" | "unavailable";
  usage: boolean;
  notifications: boolean;
};
export function describe(state: CapabilityState) {
  return [
    state.health === "available"
      ? "Health Connect available. No data types selected."
      : state.health === "update"
        ? "Install or update Health Connect to make it available."
        : "Health Connect unavailable on this device.",
    state.usage
      ? "Usage Access allowed. No app activity is collected."
      : "Usage Access off. Review it in Special app access in Android Settings.",
    state.notifications
      ? "Android allows notifications. Push is not registered."
      : "Notifications off. Review app notifications in Android Settings.",
  ];
}
