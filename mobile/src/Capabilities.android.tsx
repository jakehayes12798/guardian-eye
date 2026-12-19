import React, { useEffect, useState } from "react";
import { requireOptionalNativeModule } from "expo";
import { inspectCapabilities, type CapabilityState } from "./deviceStatus";
import { Action, Card, Label } from "./ui";
import { useScreenSession } from "./workspaceState";

const adapter = requireOptionalNativeModule<{
  inspect(): Promise<CapabilityState>;
}>("GuardianEyeCapabilities");

export function Capabilities() {
  const { revision, ready } = useScreenSession();
  const [status, setStatus] = useState<string[]>([]);
  const [refresh, setRefresh] = useState(0);
  const [checking, setChecking] = useState(true);
  useEffect(() => {
    if (!ready) return;
    let active = true;
    setChecking(true);
    void inspectCapabilities(adapter, (stage, code) =>
      console.warn("GuardianEye Android diagnostic", { stage, code }),
    ).then((next) => {
      if (active) {
        setStatus(next);
        setChecking(false);
      }
    });
    return () => {
      active = false;
    };
  }, [ready, revision, refresh]);
  return (
    <Card>
      <Label kind="heading">This phone</Label>
      <Label>
        GuardianEye push alerts and background uploads are unavailable in this
        build.
      </Label>
      {checking ? (
        <Label kind="status">Checking Android permissions…</Label>
      ) : (
        status.map((item) => <Label key={item}>{item}</Label>)
      )}
      <Action
        title="Check phone permissions again"
        disabled={checking}
        onPress={() => setRefresh((value) => value + 1)}
      />
    </Card>
  );
}
