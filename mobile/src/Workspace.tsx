import React from "react";
import { Button, Text, View } from "react-native";
import type { Gateway } from "./gateway";

export type WorkspaceProps = { gateway: Gateway; logout: () => void };
export function Workspace({ gateway, logout }: WorkspaceProps) {
  return (
    <View style={{ padding: 24, gap: 16 }}>
      <Text style={{ color: "white" }}>
        {gateway.has("get_guardianeye_version")
          ? "Connected to GuardianEye"
          : "Connected. Check your Lens permissions."}
      </Text>
      <Button title="Sign out" onPress={logout} />
    </View>
  );
}
