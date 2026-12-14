import React, { useRef, useState, useEffect } from "react";
import { openBrowserAsync } from "expo-web-browser";
import { type Gateway, message } from "./gateway";
import { handoff } from "./handoffs";
import { Action, Label } from "./ui";
export function Handoff({
  gateway,
  title,
  kind,
  item,
}: {
  gateway: Gateway;
  title: string;
  kind: "bank" | "report";
  item?: string;
}) {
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
    kind === "bank" ? "start_plaid_link" : "start_credit_report_import";
  if (!gateway.has(tool)) return null;
  async function launch() {
    if (pending.current) return;
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      const result = await gateway.call(tool, {
        person: "me",
        ...(item ? { reconnectItemId: item } : {}),
      });
      if (active.current)
        await openBrowserAsync(handoff(result, gateway.origin, kind));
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
            {title} for your own account? This will open a one-use gateway link
            in your browser.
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
