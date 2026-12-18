import { GatewayError, object, rows } from "./gateway.ts";
import { field, parts, timestamp } from "./lensViews.ts";

export function connections(
  data: unknown,
  bank: boolean,
  canOpenPortal = false,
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
    return {
      title: bank
        ? field(row.institution, "Bank")
        : parts(row.person, row.provider),
      value: parts(
        row.status,
        needsAuth
          ? bank
            ? "Sign in again with Reconnect."
            : canOpenPortal
              ? "Sign in again under My patient portal sign-in."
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
