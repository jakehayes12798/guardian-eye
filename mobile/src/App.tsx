import React, { useEffect, useRef, useState } from "react";
import {
  ActivityIndicator,
  AppState,
  Image,
  ScrollView,
  StatusBar,
  Text,
  useColorScheme,
  View,
} from "react-native";
import { useNetworkState } from "expo-network";
import { SafeAreaProvider, SafeAreaView } from "react-native-safe-area-context";
import { protect } from "./protection";
import { enforcePrivacy } from "./privacy";
import { AccessError, type Gateway, message, SessionError } from "./gateway";
import { SignInCancelled } from "./session";
import { client } from "./native";
import { chrome } from "./chrome";
import { Workspace } from "./Workspace";
import { shouldReconnectOnResume } from "./lifecycle";
import { Action, Label } from "./ui";

type Stage =
  | "signed-out"
  | "browser"
  | "connecting"
  | "ready"
  | "connection-error"
  | "expired"
  | "signing-out";
type Operation = "login" | "connect" | "logout";
type WorkspaceSession = { gateway: Gateway; member: string; revision: number };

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
  const offline =
    network.isConnected === false || network.isInternetReachable === false;
  const [active, setActive] = useState(AppState.currentState === "active");
  const [stage, setStage] = useState<Stage>("signed-out");
  const [workspace, setWorkspace] = useState<WorkspaceSession>();
  const [notice, setNotice] = useState("");
  const [diagnostic, setDiagnostic] = useState("");
  const [details, setDetails] = useState(false);
  const authenticated = useRef(false);
  const needsValidation = useRef(false);
  const current = useRef<Gateway | undefined>(undefined);
  const previous = useRef<WorkspaceSession | undefined>(undefined);
  const running = useRef(false);
  const offlineRef = useRef(offline);
  const runRef = useRef<(operation: Operation) => Promise<void>>(
    async () => {},
  );
  offlineRef.current = offline;
  if (offline && authenticated.current) needsValidation.current = true;

  function discard() {
    current.current?.close();
    current.current = undefined;
    previous.current = undefined;
    setWorkspace(undefined);
  }

  useEffect(() => {
    let last = AppState.currentState ?? "unknown";
    const listener = AppState.addEventListener("change", (state) => {
      const resumed = shouldReconnectOnResume(
        last,
        state,
        authenticated.current,
      );
      last = state;
      if (state !== "active" && authenticated.current)
        needsValidation.current = true;
      setActive(state === "active");
      if (resumed && needsValidation.current && !offlineRef.current)
        void runRef.current("connect");
    });
    return () => {
      listener.remove();
      current.current?.close();
    };
  }, []);

  useEffect(() => {
    if (active && !offline && needsValidation.current && authenticated.current)
      void runRef.current("connect");
  }, [active, offline]);

  async function run(operation: Operation) {
    const account = client;
    if (!account || running.current) return;
    running.current = true;
    setNotice("");
    setDiagnostic("");
    setDetails(false);
    try {
      if (operation === "logout") {
        authenticated.current = false;
        needsValidation.current = false;
        discard();
        setStage("signing-out");
        await account.logout();
        setStage("signed-out");
        return;
      }
      if (operation === "login") {
        discard();
        authenticated.current = false;
        setStage("browser");
        await account.login();
        authenticated.current = true;
      }
      if (!authenticated.current) return;
      needsValidation.current = true;
      setStage("connecting");

      const member = await account.member();
      if (previous.current && previous.current.member !== member) discard();
      const gateway: Gateway =
        current.current ??
        account.gateway((reason) => {
          if (current.current !== gateway) return;
          authenticated.current = false;
          needsValidation.current = false;
          discard();
          setDiagnostic(reason);
          setStage("expired");
          void account.clear().catch((error) => setDiagnostic(message(error)));
        }, member);
      current.current = gateway;
      await gateway.connect();
      if (current.current !== gateway) return;
      const next = {
        gateway,
        member,
        revision: (previous.current?.revision ?? -1) + 1,
      };
      previous.current = next;
      needsValidation.current = offlineRef.current;
      setWorkspace(next);
      setStage("ready");
    } catch (error) {
      setDiagnostic(error instanceof SignInCancelled ? "" : message(error));
      if (error instanceof SessionError) {
        const shouldClear = authenticated.current;
        authenticated.current = false;
        needsValidation.current = false;
        discard();
        setStage("expired");
        if (shouldClear)
          void account
            .clear()
            .catch((reason) => setDiagnostic(message(reason)));
      } else if (authenticated.current) {
        if (error instanceof AccessError) {
          discard();
          setNotice(
            "This account cannot access your home server. Ask the person who manages it to check your access.",
          );
        } else {
          setNotice(
            "GuardianEye couldn’t reach your home server. Check your connection and try again.",
          );
        }
        setStage("connection-error");
      } else {
        setStage("signed-out");
        setNotice(
          operation === "logout"
            ? "Sign-out needs attention. Open connection details for the next step."
            : error instanceof SignInCancelled
              ? "Sign-in was cancelled. You can try again when you’re ready."
              : "GuardianEye couldn’t finish signing in. Try again, or ask the person who manages your home server for help.",
        );
      }
    } finally {
      running.current = false;
    }
  }
  runRef.current = run;

  const visible =
    active && !offline && !needsValidation.current && stage === "ready";
  const { palette, barStyle } = chrome(true, useColorScheme() === "dark");
  const busy =
    stage === "browser" || stage === "connecting" || stage === "signing-out";

  if (privacy !== "ready")
    return (
      <View
        style={{
          backgroundColor: palette.bg,
          flex: 1,
          justifyContent: "center",
          padding: 30,
        }}
      >
        {privacy === "checking" ? (
          <ActivityIndicator
            accessibilityLabel="Checking screen protection"
            color={palette.accent}
          />
        ) : (
          <Text
            accessibilityRole="alert"
            style={{ fontSize: 18, color: palette.text }}
          >
            Screen protection failed. Check the device log for GuardianEye
            privacy diagnostics, then restart the app before signing in.
          </Text>
        )}
      </View>
    );

  return (
    <SafeAreaProvider>
      <SafeAreaView style={{ flex: 1, backgroundColor: palette.bg }}>
        <StatusBar barStyle={barStyle} />
        {workspace && (
          <Workspace
            {...workspace}
            ready={visible}
            logout={() => run("logout")}
          />
        )}
        {active && !visible && (
          <ScrollView
            contentContainerStyle={{
              flexGrow: 1,
              justifyContent: "center",
              padding: 24,
              gap: 14,
              width: "100%",
              maxWidth: 490,
              alignSelf: "center",
            }}
          >
            <Image
              accessible={false}
              source={require("../assets/icon.png")}
              style={{ width: 58, height: 58, borderRadius: 14 }}
            />
            <Label kind="title">GuardianEye</Label>
            {!client ? (
              <>
                <Label kind="heading">Connect to your household</Label>
                <Label>
                  This build isn’t connected to your household. Ask the person
                  who sent it for your household’s GuardianEye install.
                </Label>
                <Action
                  title="Build details"
                  expanded={details}
                  onPress={() => setDetails(!details)}
                />
                {details && (
                  <Label>
                    Development build. Set the public connection details in
                    mobile/.env and rebuild.
                  </Label>
                )}
              </>
            ) : (
              <>
                <Label kind="heading">
                  {offline
                    ? "You’re offline"
                    : stage === "browser"
                      ? "Opening sign-in"
                      : stage === "connecting"
                        ? "Connecting to your home server"
                        : stage === "signing-out"
                          ? "Signing out"
                          : stage === "connection-error"
                            ? "Home server unavailable"
                            : stage === "expired"
                              ? "Sign in again"
                              : "Sign in to your household"}
                </Label>
                <Label kind={notice && !offline ? "alert" : "status"}>
                  {offline
                    ? "Reconnect to Wi-Fi or mobile data to continue."
                    : stage === "browser"
                      ? "Use your own household account in the browser. GuardianEye will reopen when you finish."
                      : stage === "connecting"
                        ? workspace
                          ? "Reconnecting to your home server…"
                          : "Checking that your account can reach your home server…"
                        : stage === "signing-out"
                          ? "Clearing this device’s session…"
                          : stage === "expired"
                            ? "Your session expired or was rejected. Sign in again with your household account."
                            : notice ||
                              "Use your own household account. Sign-in opens in the browser, then returns you here."}
                </Label>
                {busy && <ActivityIndicator color={palette.accent} />}
                {!busy &&
                  !offline &&
                  (authenticated.current ? (
                    <Action
                      title="Try connecting again"
                      primary
                      onPress={() => run("connect")}
                    />
                  ) : (
                    <Action
                      title={stage === "expired" ? "Sign in again" : "Sign in"}
                      primary
                      onPress={() => run("login")}
                    />
                  ))}
                {!busy && authenticated.current && (
                  <Action title="Sign out" onPress={() => run("logout")} />
                )}
                {!!diagnostic && (
                  <Action
                    title="Connection details"
                    expanded={details}
                    onPress={() => setDetails(!details)}
                  />
                )}
                {!!diagnostic && details && <Label>{diagnostic}</Label>}
              </>
            )}
          </ScrollView>
        )}
      </SafeAreaView>
    </SafeAreaProvider>
  );
}
