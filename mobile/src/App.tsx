import React from "react";
import { Image, Text, View } from "react-native";
import Constants from "expo-constants";
import { usePreventScreenCapture } from "expo-screen-capture";

export default function App() {
  usePreventScreenCapture();
  return (
    <View
      style={{
        flex: 1,
        justifyContent: "center",
        padding: 28,
        backgroundColor: "#101f32",
      }}
    >
      <Image
        source={require("../assets/icon.png")}
        style={{ width: 80, height: 80 }}
      />
      <Text
        accessibilityRole="header"
        style={{ color: "#fff", fontSize: 34, fontWeight: "700" }}
      >
        GuardianEye
      </Text>
      <Text style={{ color: "#91e3d8", fontSize: 18, marginTop: 16 }}>
        {Constants.expoConfig?.extra?.gateway
          ? "Gateway configured"
          : "Set the public connection details in mobile/.env and rebuild to connect."}
      </Text>
    </View>
  );
}
