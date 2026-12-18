import React, { useRef, useState, useEffect } from "react";
import { openBrowserAsync } from "expo-web-browser";
import { type Arguments, type Gateway, message } from "./gateway";
import { handoff, portalProvider, type HealthPortal } from "./handoffs";
import { Action, Label } from "./ui";
export function Handoff({
  gateway,
  title,
  kind,
  item,
  portal,
}: {
  gateway: Gateway;
  title: string;
} & (
  | { kind: "bank"; item?: string; portal?: never }
  | { kind: "report"; item?: never; portal?: never }
  | { kind: "portal"; portal: HealthPortal; item?: never }
)) {
  const [confirm, setConfirm] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const active = useRef(true);
  const pending = useRef(false);
  useEffect(() => {
    active.current = true;
    return () => {
      active.current = false;
    };
  }, []);
  const tool =
    kind === "bank"
      ? "start_plaid_link"
      : kind === "portal"
        ? "start_health_connection"
        : "start_credit_report_import";
  if (!gateway.has(tool)) return null;
  async function launch() {
    if (pending.current) return;
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      const args: Arguments = { person: "me" };
      if (portal) {
        const directory = await gateway.call("list_health_providers", {
          nameContains: portal.title,
        });
        args.provider = portalProvider(directory, portal.title);
        args.systemSlug = portal.slug;
      } else if (item) {
        args.reconnectItemId = item;
      }
      if (!active.current) return;
      const result = await gateway.call(tool, args);
      if (active.current)
        await openBrowserAsync(handoff(result, gateway.origin, kind, portal));
    } catch (reason) {
      if (active.current) setError(message(reason));
    } finally {
      pending.current = false;
      if (active.current) {
        setBusy(false);
        setConfirm(false);
      }
    }
  }
  return (
    <>
      {!!error && <Label kind="alert">{error}</Label>}
      {confirm ? (
        <>
          <Label>
            {title} for your own account? This opens a one-use sign-in or upload
            link in your browser.
          </Label>
          <Action
            title="Continue in browser"
            primary
            disabled={busy}
            onPress={launch}
          />
          <Action
            title="Cancel"
            disabled={busy}
            onPress={() => setConfirm(false)}
          />
        </>
      ) : (
        <Action title={title} onPress={() => setConfirm(true)} />
      )}
    </>
  );
}
