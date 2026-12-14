import { GatewayError, object, rows } from "./gateway.ts";
import { field, parts, timestamp } from "./lensViews.ts";

export function connections(data: unknown, bank: boolean) {
  return rows(object(data).connections).map((row) => {
    const needsAuth =
      row.status === "needs-reconnect" || row.needsSignIn === true;
    const partial =
      !bank &&
      (row.partialSync === true ||
        (row.partialSync === undefined &&
          field(row.lastError).startsWith(
            "The last sync imported available data",
          )));
    return {
      title: bank
        ? field(row.institution, "Bank")
        : parts(row.person, row.provider),
      value: parts(
        row.status,
        needsAuth
          ? bank
            ? "Sign in again with Reconnect."
            : "Sign in again through the Health portal connection on the home server."
          : partial
            ? "Partial sync. Available records were imported. Review Health sync details on the home server for missing records."
            : row.lastError
              ? bank
                ? "Sync failed. Review the Plaid connection error on the home server before retrying."
                : "Sync failed. Wait for the next sync. If it fails again, review Health connection details on the home server."
              : "",
      ),
      detail: row.lastSyncedAt
        ? "Last sync " + timestamp(row.lastSyncedAt)
        : "No successful sync reported",
      reconnect: bank && needsAuth ? field(row.itemId) : "",
    };
  });
}

export function handoff(
  data: unknown,
  origin: string,
  kind: "bank" | "report",
) {
  const result = object(data);
  const bank = kind === "bank";
  const raw = field(bank ? result.linkUrl : result.uploadUrl);
  const expires = Date.parse(field(result.expiresAt));
  try {
    const url = new URL(raw);
    if (
      url.protocol === "https:" &&
      url.origin === origin &&
      !url.username &&
      !url.password &&
      expires > Date.now() &&
      (bank
        ? url.pathname === "/plaid/link" &&
          /^\?state=[a-zA-Z0-9_-]+$/.test(url.search) &&
          !url.hash
        : url.pathname === "/finance/credit-report/import" &&
          /^#state=[a-zA-Z0-9_-]+$/.test(url.hash) &&
          !url.search)
    )
      return url.href;
  } catch {}
  throw new GatewayError(
    "The gateway link is invalid or expired. Check the public gateway address and request a new link.",
  );
}
