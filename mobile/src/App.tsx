import React, { useEffect, useRef, useState } from "react";
import {
  ActivityIndicator,
  AppState,
  Button,
  Image,
  ScrollView,
  Text,
  View,
} from "react-native";
import { protect } from "./protection";
import { enforcePrivacy } from "./privacy";
import { useNetworkState } from "expo-network";
import { SafeAreaProvider, SafeAreaView } from "react-native-safe-area-context";
import { Gateway, message } from "./gateway";
import { client } from "./native";
import { Workspace } from "./Workspace";

export default function App() {
  const [privacy, setPrivacy] = useState<"checking" | "ready" | "blocked">(
    "checking",
  );
  useEffect(() => {
    let active = true;
    void enforcePrivacy(protect).then((state) => {
      if (active) setPrivacy(state);
    });
    return () => {
      active = false;
    };
  }, []);
  const network = useNetworkState();
  const [active, setActive] = useState(AppState.currentState === "active");
  const [gateway, setGateway] = useState<Gateway>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const current = useRef<Gateway | undefined>(undefined);
  const offline =
    network.isConnected === false || network.isInternetReachable === false;
  const reset = () => {
    current.current?.close();
    current.current = undefined;
    setGateway(undefined);
  };
  useEffect(() => {
    const listener = AppState.addEventListener("change", (state) =>
      setActive(state === "active"),
    );
    return () => {
      listener.remove();
      current.current?.close();
    };
  }, []);
  async function run(action: "login" | "logout" | "retry") {
    const account = client;
    if (!account || busy) return;
    setBusy(true);
    setError("");
    reset();
    try {
      if (action === "logout") {
        await account.logout();
        return;
      }
      if (action === "login") await account.login();
      const connection = account.gateway(() => {
        if (current.current !== connection) return;
        reset();
        setError("Your session ended. Sign in again.");
        void account.clear().catch((reason) => setError(message(reason)));
      });
      current.current = connection;
      await connection.connect();
      if (current.current === connection) setGateway(connection);
    } catch (reason) {
      setError(message(reason));
    } finally {
      setBusy(false);
    }
  }
  if (privacy !== "ready")
    return (
      <View
        style={{
          backgroundColor: "#101f32",
          flex: 1,
          justifyContent: "center",
          padding: 30,
        }}
      >
        {privacy === "checking" ? (
          <ActivityIndicator color="white" />
        ) : (
          <Text
            accessibilityRole="alert"
            style={{ fontSize: 18, color: "white" }}
          >
            Screen protection could not start. Update the native app and restart
            before signing in.
          </Text>
        )}
      </View>
    );
  return (
    <SafeAreaProvider>
      <SafeAreaView style={{ flex: 1, backgroundColor: "#101f32" }}>
        {!active ? null : gateway && !offline ? (
          <Workspace gateway={gateway} logout={() => run("logout")} />
        ) : (
          <ScrollView
            contentContainerStyle={{
              flexGrow: 1,
              justifyContent: "center",
              padding: 28,
              gap: 18,
            }}
          >
            <Image
              source={require("../assets/icon.png")}
              style={{ width: 84, height: 84 }}
            />
            <Text
              accessibilityRole="header"
              style={{ fontSize: 36, fontWeight: "700", color: "white" }}
            >
              GuardianEye
            </Text>
            <Text style={{ color: "#c5d4df", fontSize: 18 }}>
              {!client
                ? "Set the public connection details in mobile/.env and rebuild to connect."
                : offline
                  ? "Offline. Reconnect to load fresh data."
                  : "Sign in with your own household account. Your records stay on your home server."}
            </Text>
            {!!error && (
              <Text
                accessibilityRole="alert"
                style={{ color: "#ffd392", fontSize: 17 }}
              >
                {error}
              </Text>
            )}
            {busy ? (
              <ActivityIndicator color="#91e3d8" />
            ) : (
              client && (
                <View style={{ gap: 16 }}>
                  {!offline && (
                    <Button
                      title="Sign in with Auth0"
                      onPress={() => run("login")}
                    />
                  )}
                  {error !== "" && current.current && !offline && (
                    <Button
                      title="Retry connection"
                      onPress={() => run("retry")}
                    />
                  )}
                  {(gateway || error !== "") && (
                    <Button title="Sign out" onPress={() => run("logout")} />
                  )}
                </View>
              )
            )}
          </ScrollView>
        )}
      </SafeAreaView>
    </SafeAreaProvider>
  );
}
