import { GatewayError, object, rows } from "./gateway.ts";
import { field, parts, timestamp } from "./lensViews.ts";

export function connections(data: unknown, bank: boolean) {
  return rows(object(data).connections).map((row) => {
    const needsAuth =
      row.status === "needs-reconnect" || row.needsSignIn === true;
    return {
      title: bank
        ? field(row.institution, "Bank")
        : parts(row.person, row.provider),
      value: parts(
        row.status,
        needsAuth
          ? "Sign in again"
          : row.lastError
            ? "Sync failed. Check with your provider."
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
