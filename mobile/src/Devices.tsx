import React, { useState, useRef } from "react";
import { message, object, rows, type Gateway, GatewayError } from "./gateway";
import { field, parts, timestamp } from "./lensViews";
import { Action, Card, Field, Label } from "./ui";
import { Results } from "./Results";
import { useScreenSession } from "./workspaceState";

type Selection = {
  id: string;
  name: string;
  rename: boolean;
  revision: number;
};

export function Devices({
  gateway,
  scrollToTop,
}: {
  gateway: Gateway;
  scrollToTop?: () => void;
}) {
  const { revision } = useScreenSession();
  const [refresh, setRefresh] = useState(0);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState<{ revision: number; text: string }>();
  const [selection, setSelection] = useState<Selection>();
  const [label, setLabel] = useState("");
  const [busy, setBusy] = useState(false);
  const pending = useRef(false);
  const selected = selection?.revision === revision ? selection : undefined;

  async function save() {
    if (!selected || pending.current) return;
    const { id, rename, name } = selected;
    const newName = label.trim();
    const tool = rename ? "rename_mobile_device" : "revoke_mobile_device";
    if (!gateway.has(tool) || (rename && !newName)) return;
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      const result = object(
        await gateway.call(tool, { id, ...(rename ? { label: newName } : {}) }),
      );
      if (result.id !== id)
        throw new GatewayError(
          "The home server didn’t confirm this session. Refresh to check its status before retrying.",
        );
      setNotice({
        revision,
        text: rename
          ? "Device name saved as " + newName + "."
          : "Signed out session " + name + ".",
      });
      setSelection(undefined);
      setRefresh((value) => value + 1);
    } catch (reason) {
      setError(message(reason));
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }

  function select(next: Selection, name = "") {
    setLabel(name);
    setSelection(next);
    setNotice(undefined);
    setError("");
    scrollToTop?.();
  }

  return (
    <>
      {selected && (
        <Card>
          <Label kind="heading">
            {selected.rename ? "Rename " : "Sign out "}
            {selected.name}?
          </Label>
          {selected.rename ? (
            <Field
              label="Device name"
              value={label}
              maxLength={48}
              onChangeText={setLabel}
              editable={!busy}
              invalid={!!error}
            />
          ) : (
            <Label>
              This device session loses access on its next request. Someone can
              register it again by signing in.
            </Label>
          )}
          {busy && (
            <Label kind="status">
              {selected.rename
                ? "Saving device name…"
                : "Signing out this session…"}
            </Label>
          )}
          {!!error && <Label kind="alert">{error}</Label>}
          <Action
            title={
              selected.rename ? "Save device name" : "Sign this session out"
            }
            primary={selected.rename}
            destructive={!selected.rename}
            disabled={busy || (selected.rename && !label.trim())}
            onPress={save}
          />
          <Action
            title="Cancel"
            disabled={busy}
            onPress={() => setSelection(undefined)}
          />
        </Card>
      )}
      {notice?.revision === revision && (
        <Label kind="status">{notice.text}</Label>
      )}
      <Results
        gateway={gateway}
        title="My device sessions"
        tool="list_mobile_devices"
        refreshToken={refresh}
        retainOnRefresh={false}
        emptyMessage="No signed-in device sessions were returned."
        project={(data) =>
          rows(data).map((row) => {
            const id = field(row.id);
            const name = parts(
              row.label,
              field(row.platform),
              id.slice(0, 6),
              row.current ? "This session" : "",
            );
            return {
              title: name,
              detail: "Last seen " + timestamp(row.lastSeen),
              action: id && !selected && !busy && (
                <>
                  {gateway.has("rename_mobile_device") && (
                    <Action
                      title="Rename device"
                      accessibilityLabel={"Rename " + name}
                      onPress={() =>
                        select(
                          { id, name, rename: true, revision },
                          field(row.label),
                        )
                      }
                    />
                  )}
                  {gateway.has("revoke_mobile_device") && !row.current && (
                    <Action
                      title="Sign this session out"
                      accessibilityLabel={"Sign out " + name}
                      destructive
                      onPress={() =>
                        select({ id, name, rename: false, revision })
                      }
                    />
                  )}
                </>
              ),
            };
          })
        }
      />
    </>
  );
}
