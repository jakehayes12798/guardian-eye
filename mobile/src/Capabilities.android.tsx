import React, { useEffect, useState } from "react";
import { requireOptionalNativeModule } from "expo";
import { inspectCapabilities, type CapabilityState } from "./deviceStatus";
import { Card, Label } from "./ui";
const adapter = requireOptionalNativeModule<{
  inspect(): Promise<CapabilityState>;
}>("GuardianEyeCapabilities");

export function Capabilities() {
  const [status, setStatus] = useState<string[]>([]);
  useEffect(() => {
    let active = true;
    async function check() {
      const statuses = await inspectCapabilities(adapter, (stage, code) =>
        console.warn("GuardianEye Android diagnostic", { stage, code }),
      );
      if (active) setStatus(statuses);
    }
    void check();
    return () => {
      active = false;
    };
  }, []);
  return (
    <Card>
      <Label kind="heading">This phone</Label>
      {status.map((item) => (
        <Label key={item}>{item}</Label>
      ))}
      <Label kind="caption">Background collection and uploads are off.</Label>
    </Card>
  );
}
