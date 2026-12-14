import React from "react";
import { Card, Label } from "./ui";

export function Capabilities() {
  return (
    <Card>
      <Label kind="heading">This Apple device</Label>
      <Label>
        Screen protection is on. GuardianEye doesn’t collect HealthKit or Screen
        Time data. Push and background sync are unavailable in this build.
      </Label>
    </Card>
  );
}
