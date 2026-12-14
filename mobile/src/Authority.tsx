import React, { useEffect, useRef, useState } from "react";
import {
  authority,
  decide,
  emergencyVersion,
  label,
  signal,
  type Decision,
} from "./monitor";
import { message, type Gateway } from "./gateway";
import { loadQuery, type Snapshot } from "./query";
import { Label, Card, Action } from "./ui";
import { Results } from "./Results";

type Props = { gateway: Gateway };
export function Authority({ gateway }: Props) {
  const [revision, refresh] = useState(0);
  const [busy, setBusy] = useState(false);
  const running = useRef(false);
  const [notice, setNotice] = useState("");
  if (!gateway.has("get_mobile_authority")) return null;
  const writable = gateway.has("change_mobile_monitor");
  async function change(operation: Decision, version: string) {
    if (running.current) return;
    running.current = true;
    setBusy(true);
    setNotice("");
    try {
      await decide(gateway, operation, version);
      setNotice(
        operation === "emergency"
          ? "Your mobile monitors are paused across this login."
          : "The gateway confirmed your decision.",
      );
    } catch (error) {
      setNotice(
        message(error) + " Review the latest state below before trying again.",
      );
    } finally {
      refresh((v) => v + 1);
      setBusy(false);
      running.current = false;
    }
  }
  return (
    <>
      <Label kind="heading">Automation and authority</Label>
      <Label>
        Only you can authorize this monitor for your login. It can count
        reminders. It cannot contact anyone, prepare actions or change records.
        To edit or resume, pause first and approve a new schedule.
      </Label>
      {writable ? (
        <Action
          title={label("emergency")}
          disabled={busy}
          onPress={() => change("emergency", emergencyVersion)}
        />
      ) : (
        <Label>
          Read-only access. Use a write-enabled session to change your monitor.
        </Label>
      )}
      {!!notice && <Label kind="alert">{notice}</Label>}
      {!busy && (
        <Results
          key={revision}
          gateway={gateway}
          tool="get_mobile_authority"
          title="My Health monitor and recent history"
          limit={4}
          project={(data) => {
            const record = authority(data);
            return [
              {
                title: "Monitor · " + record.state,
                detail: record.description,
                action:
                  writable &&
                  record.choices.map((op) => (
                    <Action
                      key={op}
                      title={label(op)}
                      onPress={() => change(op, record.version)}
                    />
                  )),
              },
              ...record.history,
            ];
          }}
        />
      )}
    </>
  );
}

export function MonitorSignal({
  gateway,
  review,
}: Props & { review: () => void }) {
  const [{ items, error }, publish] = useState<Snapshot<string>>({ error: "" });
  useEffect(() => {
    if (gateway.has("run_mobile_monitor"))
      return loadQuery(
        () => gateway.call("run_mobile_monitor"),
        signal,
        publish,
      );
  }, [gateway]);
  if (!error && !items?.length) return null;
  return (
    <Card>
      <Label kind="caption">My Health monitor</Label>
      <Label>{error || items?.[0]}</Label>
      <Action title="Review automation" onPress={review} />
    </Card>
  );
}
