import { object, rows, type Gateway, type Arguments } from "./gateway.ts";
export function field(input: unknown, fallback = "") {
  return typeof input === "string" && input.trim() ? input : fallback;
}
export function parts(...values: unknown[]) {
  return values
    .map((value) => field(value))
    .filter(Boolean)
    .join(" · ");
}
export function timestamp(value: unknown) {
  const date = new Date(field(value));
  return Number.isFinite(date.getTime()) ? date.toLocaleString() : "Unknown";
}
export type View = {
  lens: string;
  title: string;
  tool: string;
  args?: Arguments;
  emptyMessage?: string;
  project: (
    data: unknown,
  ) => { title: string; detail: string; value?: string }[];
};
export const views: View[] = [
  {
    lens: "Health",
    title: "My reminders · next 30 days",
    tool: "get_health_reminders",
    args: { person: "me", days: 30 },
    project: due,
  },
  {
    lens: "Health",
    title: "My recent records",
    tool: "search_health_records",
    args: { person: "me", limit: 20, includeProvenance: false },
    emptyMessage: "No recent clinical records to show.",
    project: (data) =>
      rows(object(data).records).map((row) => ({
        title: field(row.display, field(row.type, "Record")),
        value: field(row.status),
        detail: parts(
          row.date,
          row.type,
          row.provider,
          row.sourceKind,
          row.sourceType,
        ),
      })),
  },
  {
    lens: "Finance",
    title: "My accounts · cached balances",
    tool: "list_finance_accounts",
    args: { person: "me" },
    project: (data) =>
      rows(object(data).accounts).map((row) => ({
        title: field(row.name, "Account"),
        value:
          typeof row.currentBalance === "number"
            ? parts(row.currentBalance.toLocaleString(), row.currency)
            : "Balance unavailable",
        detail: parts(
          row.institution,
          row.type,
          "Retrieved " + timestamp(row.retrievedAt),
        ),
      })),
  },
  {
    lens: "Pets",
    title: "Household pet care · next 30 days",
    tool: "get_upcoming_due",
    args: { days: 30 },
    project: due,
  },
  {
    lens: "Pets",
    title: "Household pets",
    tool: "list_pets",
    project: (data) =>
      rows(data).map((row) => ({
        title: field(row.name, "Pet"),
        detail: parts(row.Species, row.Breed, row.Status),
      })),
  },
];
function due(data: unknown) {
  return rows(data)
    .sort((a, b) => field(a.dueOn).localeCompare(field(b.dueOn)))
    .map((row) => ({
      title: field(row.item, "Care reminder"),
      value: parts(row.status, row.dueOn),
      detail: parts(row.pet, row.person, row.kind),
    }));
}
export function available(gateway: Pick<Gateway, "has">) {
  return views.filter((view) => gateway.has(view.tool));
}
