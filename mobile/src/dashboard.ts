import { available, field, parts, type View } from "./lensViews.ts";
import { object, rows, type Gateway } from "./gateway.ts";
export const people: View[] = [
  {
    lens: "Health",
    title: "Health access",
    tool: "list_health_people",
    project: visibility,
  },
  {
    lens: "Finance",
    title: "Finance access",
    tool: "list_finance_shares",
    project: visibility,
  },
];
function visibility(data: unknown) {
  return rows(object(data).people).map((row) => ({
    title: field(row.name, "Member"),
    detail: parts(
      row.relationship,
      row.includesSensitive === true || row.includesSensitiveAccounts === true
        ? "Includes sensitive records"
        : "Standard access",
    ),
  }));
}
export function dashboard(gateway: Pick<Gateway, "has">, household = false) {
  const cards = available(gateway);
  return household
    ? [
        ...people.filter((v) => gateway.has(v.tool)),
        ...cards.filter((v) => v.lens === "Pets"),
      ]
    : cards.filter(
        (v) => v.args?.person === "me" && v.tool !== "search_health_records",
      );
}
