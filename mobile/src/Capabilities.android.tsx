import React, { useEffect, useState } from "react";
import { requireOptionalNativeModule } from "expo";
import { describe, type CapabilityState } from "./deviceStatus";
import { Card, Label } from "./ui";
const adapter = requireOptionalNativeModule<{
  inspect(): Promise<CapabilityState>;
}>("GuardianEyeCapabilities");

export function Capabilities() {
  const [status, setStatus] = useState<string[]>([]);
  useEffect(() => {
    let active = true;
    async function check() {
      try {
        if (!adapter) throw Error();
        const result = await adapter.inspect();
        if (active) setStatus(describe(result));
      } catch {
        if (active)
          setStatus([
            "Android could not report capability status. Update the native build and reopen Household.",
          ]);
      }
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
