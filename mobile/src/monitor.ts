import { object, rows, GatewayError, type Gateway } from "./gateway.ts";
import { field, timestamp } from "./lensViews.ts";

const decisions = {
  daily: ["Prepare daily check", "pending"],
  weekly: ["Prepare weekly check", "pending"],
  approve: ["Approve this schedule", "active"],
  deny: ["Deny", "revoked"],
  pause: ["Pause", "paused"],
  revoke: ["Revoke", "revoked"],
  emergency: ["Emergency pause all my mobile monitors", "emergency"],
} as const;
export type Decision = keyof typeof decisions;
export function label(operation: Decision) {
  return decisions[operation][0];
}
const empty = "00000000-0000-0000-0000-000000000000";
function validVersion(value: unknown): value is string {
  return (
    typeof value === "string" &&
    /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i.test(value)
  );
}
function invalid(): never {
  throw new GatewayError(
    "The gateway did not confirm the monitor state. Refresh authority before making a decision.",
  );
}
export function authority(value: unknown) {
  const { state, scope, trigger, version, intervalDays, expiresAt, history } =
    object(value);
  if (
    !validVersion(version) ||
    !field(scope) ||
    !field(trigger) ||
    typeof state !== "string" ||
    !["off", "pending", "active", "paused", "emergency", "revoked"].includes(
      state,
    ) ||
    (state === "off"
      ? version !== empty
      : version === empty ||
        ![1, 7].includes(Number(intervalDays)) ||
        typeof intervalDays !== "number")
  )
    invalid();
  const choices: Decision[] = [];
  if (state === "pending") {
    if (timestamp(expiresAt) === "Unknown") invalid();
    choices.push("approve", "deny");
  } else if (state === "active") choices.push("pause", "revoke");
  else {
    choices.push("daily", "weekly");
    if (state === "paused" || state === "emergency") choices.push("revoke");
  }
  return {
    state,
    version,
    choices,
    description: [
      scope,
      trigger,
      intervalDays === 1
        ? "At most once every 24 hours."
        : intervalDays === 7
          ? "At most once every 7 days."
          : "",
      state === "pending"
        ? "Approval expires " +
          timestamp(expiresAt) +
          ". Deny to discard or replace an expired proposal."
        : "",
    ]
      .filter(Boolean)
      .join(" "),
    history: rows(history).map((row) => ({
      title: field(row.operation, "Unknown decision"),
      detail:
        timestamp(row.at) +
        " · " +
        (row.intervalDays === 7 ? "weekly" : "daily") +
        referenceHint(row.reference),
    })),
  };
}
export async function decide(
  gateway: Gateway,
  operation: Decision,
  version: string,
) {
  const result = object(
    await gateway.call("change_mobile_monitor", { operation, version }),
  );
  if (
    !validVersion(result.version) ||
    result.version === version ||
    result.version === empty ||
    result.state !== decisions[operation][1]
  )
    invalid();
}
export const emergencyVersion = empty;
function referenceHint(value: unknown) {
  return typeof value === "string" && /^[a-f0-9]{32}$/.test(value)
    ? " Give the gateway operator reference " + value + "."
    : "";
}
export function signal(data: unknown) {
  const list = rows(data);
  if (list.length > 1) invalid();
  return list.map(({ state, due, reference }) => {
    if (state === "paused")
      return (
        "Check paused. Review Health access and reminder sources before approving again." +
        referenceHint(reference)
      );
    if (
      state !== "active" ||
      typeof due !== "number" ||
      !Number.isSafeInteger(due) ||
      due < 0
    )
      invalid();
    return due + " opted-in Health reminders due today or overdue.";
  });
}
