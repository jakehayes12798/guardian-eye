import React, { useState, useRef } from "react";
import { TextInput } from "react-native";
import { message, object, rows, type Gateway, GatewayError } from "./gateway";
import { field, parts, timestamp } from "./lensViews";
import { Action, Label, usePalette } from "./ui";
import { Results } from "./Results";

export function Devices({ gateway }: { gateway: Gateway }) {
  const [revision, setRevision] = useState(0);
  const [error, setError] = useState("");
  const [selected, setSelected] = useState<{
    id: string;
    label: string;
    rename: boolean;
  }>();
  const [label, setLabel] = useState("");
  const [busy, setBusy] = useState(false);
  const pending = useRef(false);
  const c = usePalette();
  async function save() {
    if (!selected || pending.current) return;
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      const { id, rename } = selected;
      const result = object(
        await gateway.call(
          rename ? "rename_mobile_device" : "revoke_mobile_device",
          { id, ...(rename ? { label: label.trim() } : {}) },
        ),
      );
      if (result.id !== id)
        throw new GatewayError(
          "The gateway did not confirm this device. Refresh to check its registration.",
        );
      setSelected(undefined);
      setRevision((v) => v + 1);
    } catch (reason) {
      setError(message(reason));
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }
  if (selected)
    return (
      <>
        <Label kind="heading">
          {selected.rename ? "Rename " : "Disconnect "}
          {selected.label}?
        </Label>
        {selected.rename ? (
          <TextInput
            accessibilityLabel="New device label"
            value={label}
            maxLength={48}
            onChangeText={setLabel}
            style={{
              color: c.text,
              minHeight: 48,
              borderWidth: 1,
              borderColor: c.line,
              fontSize: 16,
              padding: 12,
            }}
          />
        ) : (
          <Label>
            Access will stop for this session on the next request. A new sign-in
            can register again.
          </Label>
        )}
        {!!error && <Label kind="alert">{error}</Label>}
        <Action
          title={selected.rename ? "Save label" : "Disconnect session"}
          disabled={busy || (selected.rename && !label.trim())}
          onPress={save}
        />
        <Action
          title="Cancel"
          disabled={busy}
          onPress={() => {
            setSelected(undefined);
            setError("");
          }}
        />
      </>
    );
  return (
    <Results
      key={revision}
      gateway={gateway}
      title="My device sessions"
      tool="list_mobile_devices"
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
            action: (
              <>
                {gateway.has("rename_mobile_device") && (
                  <Action
                    title="Rename"
                    onPress={() => {
                      setLabel(field(row.label));
                      setSelected({ id, label: name, rename: true });
                    }}
                  />
                )}
                {gateway.has("revoke_mobile_device") && !row.current && (
                  <Action
                    title="Disconnect"
                    onPress={() =>
                      setSelected({ id, label: name, rename: false })
                    }
                  />
                )}
              </>
            ),
          };
        })
      }
    />
  );
}
