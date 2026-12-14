import { Authority } from "./Authority";
import { Capabilities } from "./Capabilities";
import { Devices } from "./Devices";
import { Integrations } from "./Integrations";
import React, { useRef, useState } from "react";
import { message } from "./gateway";
import { grants, revoke } from "./grants";
import { SharingOverview } from "./SharingOverview";
import { Action, Card, Label } from "./ui";
import { Results } from "./Results";
import type { Screen } from "./Workspace";

type Grant = ReturnType<typeof grants>[number];
export function Household({ gateway, open }: Screen) {
  const [selected, setSelected] = useState<Grant>();
  const [revision, setRevision] = useState(0);
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const running = useRef(false);
  async function confirm() {
    if (!selected || running.current) return;
    running.current = true;
    setBusy(true);
    try {
      await revoke(gateway, selected.id);
      setNotice("The gateway confirmed revocation.");
    } catch (error) {
      setNotice(message(error));
    } finally {
      setSelected(undefined);
      setRevision((v) => v + 1);
      setBusy(false);
      running.current = false;
    }
  }
  if (selected)
    return (
      <Card>
        <Label kind="heading">Revoke Health access?</Label>
        <Label>{selected.title}</Label>
        <Label>{selected.detail}</Label>
        <Label>
          This removes the selected grant immediately. Other grants or
          guardianship may still apply.
        </Label>
        <Action
          title="Revoke this share"
          primary
          disabled={busy}
          onPress={confirm}
        />
        <Action
          title="Cancel"
          disabled={busy}
          onPress={() => setSelected(undefined)}
        />
      </Card>
    );
  return (
    <>
      <Label kind="heading">Sharing and access</Label>
      <Label>
        Each person chooses what to share. Create new grants on the home server.
        Viewing records does not authorize actions on someone else’s behalf.
      </Label>
      {!!notice && <Label kind="alert">{notice}</Label>}
      <Results
        key={revision}
        gateway={gateway}
        tool="list_health_shares"
        title="Active Health shares"
        project={(data) =>
          grants(data).map((grant) => ({
            ...grant,
            action: gateway.has("revoke_health_share") && (
              <Action
                title={"Revoke · " + grant.title}
                onPress={() => setSelected(grant)}
              />
            ),
          }))
        }
      />
      <SharingOverview key={"overview-" + revision} gateway={gateway} />
      <Action
        title="View access history"
        onPress={() => open("Activity", "")}
      />
      <Authority gateway={gateway} />
      <Devices gateway={gateway} />
      <Capabilities />
      <Integrations gateway={gateway} />
    </>
  );
}
