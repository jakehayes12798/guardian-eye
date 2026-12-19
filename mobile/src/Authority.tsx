import React, { useEffect, useRef, useState } from "react";
import {
  authority,
  decide,
  emergencyVersion,
  label,
  signal,
  success,
  type Decision,
} from "./monitor";
import { message, type Gateway } from "./gateway";
import { loadQuery, type Snapshot } from "./query";
import { Label, Card, Action } from "./ui";
import { Results } from "./Results";
import { useScreenSession } from "./workspaceState";

type Props = { gateway: Gateway };

export function Authority({ gateway }: Props) {
  const [revision, refresh] = useState(0);
  const [operation, setOperation] = useState<Decision>();
  const running = useRef(false);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  if (!gateway.has("get_mobile_authority")) return null;
  const writable = gateway.has("change_mobile_monitor");

  async function change(next: Decision, version: string) {
    if (!writable || running.current) return;
    running.current = true;
    setOperation(next);
    setNotice("");
    setError("");
    try {
      await decide(gateway, next, version);
      setNotice(success(next));
    } catch (reason) {
      setError(
        message(reason) + " Review the latest schedule before trying again.",
      );
    } finally {
      refresh((v) => v + 1);
      setOperation(undefined);
      running.current = false;
    }
  }

  return (
    <>
      <Card>
        <Label kind="heading">Reminder checks</Label>
        <Label>
          Only you can approve a schedule for this login. The monitor counts
          reminders. It cannot contact anyone or change records.
        </Label>
        {writable ? (
          <>
            <Action
              title={label("emergency")}
              destructive
              disabled={!!operation}
              onPress={() => change("emergency", emergencyVersion)}
            />
            <Label>
              This pauses checks across this login. An already-running check may
              finish.
            </Label>
          </>
        ) : (
          <Label>
            You can review this monitor. Sign in with a write-enabled session to
            change it.
          </Label>
        )}
        {!!operation && (
          <Label kind="status">{label(operation)} is in progress…</Label>
        )}
        {!!notice && <Label kind="status">{notice}</Label>}
        {!!error && <Label kind="alert">{error}</Label>}
      </Card>
      <Results
        gateway={gateway}
        tool="get_mobile_authority"
        title="My Health monitor and recent decisions"
        limit={4}
        refreshToken={revision}
        retainOnRefresh={false}
        project={(data) => {
          const record = authority(data);
          return [
            {
              title: record.title,
              detail: record.description,
              action:
                writable &&
                record.choices.map((op) => (
                  <Action
                    key={op}
                    title={label(op)}
                    disabled={!!operation}
                    destructive={op === "revoke"}
                    primary={op === "approve"}
                    onPress={() => change(op, record.version)}
                  />
                )),
            },
            ...record.history,
          ];
        }}
      />
    </>
  );
}

export function MonitorSignal({
  gateway,
  review,
}: Props & { review: () => void }) {
  const { revision, ready } = useScreenSession();
  const [snapshot, publish] = useState<Snapshot<string> & { revision: number }>(
    { error: "", revision: -1 },
  );
  const loaded = useRef(-1);
  useEffect(() => {
    if (
      ready &&
      loaded.current !== revision &&
      gateway.has("run_mobile_monitor")
    )
      return loadQuery(
        () => gateway.call("run_mobile_monitor"),
        signal,
        (next) => {
          if (next.items || next.error) loaded.current = revision;
          publish({ ...next, revision });
        },
      );
  }, [gateway, ready, revision]);
  if (
    snapshot.revision !== revision ||
    (!snapshot.error && !snapshot.items?.length)
  )
    return null;
  return (
    <Card>
      <Label kind="heading">My Health monitor</Label>
      <Label kind={snapshot.error ? "alert" : "body"}>
        {snapshot.error || snapshot.items?.[0]}
      </Label>
      <Action title="Review automation" onPress={review} />
    </Card>
  );
}
