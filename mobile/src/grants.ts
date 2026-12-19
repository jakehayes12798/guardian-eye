import { GatewayError, object, rows, type Gateway } from "./gateway.ts";
import { field, parts, timestamp } from "./lensViews.ts";
export function grants(data: unknown) {
  const result = object(data);
  const outgoing = rows(result.sharedByYouOrYourChildren);
  const incoming = rows(result.sharedWithYou);
  return [...outgoing, ...incoming].map((row) => ({
    id: field(row.shareId),
    title: parts(
      field(row.records, "Record owner"),
      "shared with " + field(row.with, "you"),
    ),
    detail: parts(
      row.includesSensitive === true
        ? "Includes sensitive records"
        : "Standard records",
      row.since ? "Since " + timestamp(row.since) : "",
      row.expires ? "Expires " + timestamp(row.expires) : "No expiry",
    ),
  }));
}
export async function shareActive(gateway: Pick<Gateway, "call">, id: string) {
  const shares = grants(await gateway.call("list_health_shares"));
  if (shares.some((grant) => !grant.id))
    throw new GatewayError(
      "The home server returned a share without an identifier. Ask the home server operator to check sharing before retrying.",
    );
  return shares.some((grant) => grant.id === id);
}

export async function revoke(gateway: Pick<Gateway, "call">, id: string) {
  if (!/^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i.test(id))
    throw new GatewayError(
      "The share identifier is missing or invalid. Refresh sharing before trying again.",
    );
  const result = object(
    await gateway.call("revoke_health_share", { shareId: id }),
  );
  if (result.revoked !== id)
    throw new GatewayError(
      "The gateway did not confirm this share was revoked. Refresh sharing to check its status.",
    );
}
