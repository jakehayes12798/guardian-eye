import { object, rows, GatewayError, type Gateway } from "./gateway.ts";
import { field, timestamp } from "./lensViews.ts";

const decisions = {
  daily: [
    "Propose daily reminder checks",
    "pending",
    "Daily schedule proposed. Review it before approving.",
  ],
  weekly: [
    "Propose weekly reminder checks",
    "pending",
    "Weekly schedule proposed. Review it before approving.",
  ],
  approve: [
    "Approve this schedule",
    "active",
    "The schedule is approved. Reminder checks are active.",
  ],
  deny: [
    "Discard proposed schedule",
    "revoked",
    "The proposed schedule was discarded.",
  ],
  pause: [
    "Pause reminder checks",
    "paused",
    "Reminder checks are paused. Approve a new schedule to resume.",
  ],
  revoke: [
    "Remove schedule approval",
    "revoked",
    "Schedule approval removed. Reminder checks are off.",
  ],
  emergency: [
    "Emergency pause all my mobile monitors",
    "emergency",
    "Mobile reminder checks are paused across this login.",
  ],
} as const;
export type Decision = keyof typeof decisions;
export function label(operation: Decision) {
  return decisions[operation][0];
}
export function success(operation: Decision) {
  return decisions[operation][2];
}

const titles: Record<string, string> = {
  off: "Reminder checks are off",
  pending: "Schedule awaiting approval",
  active: "Reminder checks are active",
  paused: "Reminder checks are paused",
  emergency: "Emergency pause is active",
  revoked: "Schedule approval was removed",
};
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
  const expired =
    state === "pending" && Date.parse(field(expiresAt)) <= Date.now();
  if (state === "pending") {
    if (timestamp(expiresAt) === "Unknown") invalid();
    if (!expired) choices.push("approve");
    choices.push("deny");
  } else if (state === "active") choices.push("pause", "revoke");
  else {
    choices.push("daily", "weekly");
    if (state === "paused" || state === "emergency") choices.push("revoke");
  }
  return {
    state,
    title: expired
      ? "Proposed schedule expired"
      : (titles[state] ?? "Reminder check status"),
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
        ? (expired ? "Approval expired " : "Approve by ") +
          timestamp(expiresAt) +
          (expired
            ? ". Discard this proposal to prepare another."
            : ". Checks start only after you approve.")
        : state === "paused" || state === "emergency"
          ? "Approve a new schedule to resume."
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
