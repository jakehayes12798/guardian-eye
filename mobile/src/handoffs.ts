import { GatewayError, object, rows } from "./gateway.ts";
import { field, parts, timestamp } from "./lensViews.ts";

export function connections(
  data: unknown,
  bank: boolean,
  canReconnectBank = false,
) {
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
    const reconnect =
      bank && needsAuth && canReconnectBank ? field(row.itemId) : "";
    const lastSync = timestamp(row.lastSyncedAt);
    const lastAttempt = timestamp(row.lastAttemptedAt);
    const syncAge = Date.now() - Date.parse(field(row.lastSyncedAt));
    return {
      title: bank
        ? field(row.institution, "Bank")
        : parts(row.person, row.provider),
      value: parts(
        needsAuth
          ? reconnect
            ? "Sign-in needed. Use Reconnect to sign in again."
            : "Sign-in needed. Ask your home server operator to check this connection."
          : partial
            ? "Partial sync. Available records were imported. Review Health sync details on the home server for missing records."
            : row.lastError
              ? bank
                ? "Sync failed. Review the Plaid connection error on the home server before retrying."
                : "Sync failed. Wait for the next sync. If it fails again, review Health connection details on the home server."
              : row.status === "connected" || row.status === "active"
                ? "Connected"
                : row.status === "paused"
                  ? "Sync paused"
                  : "Connection status unavailable",
      ),
      detail: parts(
        lastSync === "Unknown"
          ? "No successful sync reported"
          : "Last successful sync " + lastSync,
        Number.isFinite(syncAge) && syncAge > 7 * 86400000
          ? "Last successful sync was over 7 days ago"
          : "",
        lastAttempt === "Unknown" ? "" : "Last sync attempt " + lastAttempt,
      ),
      reconnect,
    };
  });
}

export function connectionRows(data: unknown) {
  return rows(object(data).connections);
}

export function connectionAfterBrowser(
  before: ReturnType<typeof connectionRows>,
  after: ReturnType<typeof connectionRows>,
  item?: string,
) {
  return after.some((row) => {
    if (row.status !== "active" || !field(row.itemId)) return false;
    if (item && item !== row.itemId) return false;
    const previous = before.find((entry) => entry.itemId === row.itemId);
    return item ? previous?.status === "needs-reconnect" : !previous;
  });
}

export type HealthPortal = { title: string; fhirBase: string; slug: string };

export function healthPortals(data: unknown): HealthPortal[] {
  return rows(data).flatMap((row) => {
    const title = field(row.name).trim();
    const slug = field(row.slug);
    const fhirBase = field(row.fhirBase).trim().replace(/\/+$/, "");
    try {
      const address = new URL(fhirBase);
      if (
        title &&
        /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug) &&
        address.protocol === "https:" &&
        !address.username &&
        !address.password &&
        !address.hash &&
        !address.search
      )
        return [{ title, fhirBase, slug }];
    } catch {}
    return [];
  });
}

export function portalProvider(data: unknown, title: string): string {
  const directory = object(data);
  const wanted = title.toLowerCase();
  const matches = rows(directory.providers).filter(
    (entry) => field(entry.name).trim().toLowerCase() === wanted,
  );
  const next =
    " Ask the home server operator to check the portal and provider setup.";
  if (matches.length > 1)
    throw new GatewayError(
      "GuardianEye found more than one provider named " + title + "." + next,
    );
  if (directory.hasMore === true)
    throw new GatewayError(
      "GuardianEye could not verify a unique provider for " +
        title +
        " because the results are incomplete." +
        next,
    );
  const [match] = matches;
  if (!match)
    throw new GatewayError(
      "GuardianEye could not find a provider named " + title + "." + next,
    );
  const id = field(match.id).trim();
  if (!id)
    throw new GatewayError(
      "The matching provider for " +
        title +
        " is missing its record ID." +
        next,
    );
  return id;
}

function portalLink(
  url: URL,
  origin: string,
  portal: HealthPortal | undefined,
) {
  if (!portal || url.hash) return false;
  const parameters = url.searchParams;
  const single = (name: string) =>
    parameters.getAll(name).length === 1 ? parameters.get(name) : null;
  const state = single("state");
  const challenge = single("code_challenge");
  return (
    single("aud") === portal.fhirBase &&
    single("redirect_uri") === origin + "/health-systems/callback" &&
    single("response_type") === "code" &&
    single("code_challenge_method") === "S256" &&
    typeof state === "string" &&
    /^[A-Za-z0-9_-]{16,128}$/.test(state) &&
    typeof challenge === "string" &&
    /^[A-Za-z0-9_-]{43}$/.test(challenge)
  );
}

export function handoff(
  data: unknown,
  origin: string,
  kind: "bank" | "report" | "portal",
  portal?: HealthPortal,
) {
  const result = object(data);
  const bank = kind === "bank";
  const raw = field(
    bank
      ? result.linkUrl
      : kind === "portal"
        ? result.signInLink
        : result.uploadUrl,
  );
  const expires = Date.parse(
    field(kind === "portal" ? result.expires : result.expiresAt),
  );
  try {
    const url = new URL(raw);
    if (
      url.protocol === "https:" &&
      !url.username &&
      !url.password &&
      expires > Date.now() &&
      (kind === "portal"
        ? portalLink(url, origin, portal)
        : url.origin === origin &&
          (bank
            ? url.pathname === "/plaid/link" &&
              /^\?state=[a-zA-Z0-9_-]+$/.test(url.search) &&
              !url.hash
            : url.pathname === "/finance/credit-report/import" &&
              /^#state=[a-zA-Z0-9_-]+$/.test(url.hash) &&
              !url.search))
    )
      return url.href;
  } catch {}
  throw new GatewayError(
    "The gateway link is invalid or expired. Check the public gateway address and request a new link.",
  );
}
