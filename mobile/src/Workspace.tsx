import { Ask } from "./Ask";
import { Household } from "./Household";
import { Activity } from "./Activity";
import { Home } from "./Home";
import { Lenses } from "./Lenses";
import React, { useEffect, useState } from "react";
import {
  BackHandler,
  Image,
  Pressable,
  ScrollView,
  StatusBar,
  Text,
  View,
  useColorScheme,
  useWindowDimensions,
} from "react-native";
import Svg, { Path } from "react-native-svg";
import type { Gateway } from "./gateway";
import { back, initial, navigate, tabs, type Tab } from "./navigation";
import { Action, Card, Label, usePalette } from "./ui";

const paths: Record<Tab, string> = {
  Home: "M3 10 12 3l9 7v11h-6v-7H9v7H3Z",
  Lenses: "M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z",
  Ask: "M4 4h16v13H9l-5 4ZM8 9h8m-8 4h5",
  Activity: "M2 12h5l3-8 4 16 3-8h5",
  Household:
    "M15 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM3 21a8 7 0 0 1 16 0M18 5q5 4 0 7m1 3q3 1 3 6",
};
export type WorkspaceProps = { gateway: Gateway; logout: () => void };
export type Screen = {
  gateway: Gateway;
  tab: Tab;
  detail?: string;
  open: (tab: Tab, detail?: string) => void;
};
function Content(screen: Screen) {
  if (screen.tab === "Ask") return <Ask {...screen} />;
  if (screen.tab === "Household") return <Household {...screen} />;
  if (screen.tab === "Activity") return <Activity {...screen} />;
  if (screen.tab === "Home") return <Home {...screen} />;
  if (screen.tab === "Lenses") return <Lenses {...screen} />;
  const { tab } = screen;
  return (
    <Card>
      <Label kind="heading">{tab}</Label>
      <Label>No items to display.</Label>
    </Card>
  );
}
export function Workspace({ gateway, logout }: WorkspaceProps) {
  const [state, setState] = useState(initial);
  const c = usePalette();
  const dark = useColorScheme() === "dark";
  const { width, fontScale } = useWindowDimensions();
  const { tab } = state;
  const detail = state.detail[tab];
  const open = (target: Tab, item?: string) =>
    setState((prev) => navigate(prev, target, item));
  useEffect(() => {
    const handler = BackHandler.addEventListener("hardwareBackPress", () => {
      const previous = back(state);
      if (!previous) return false;
      setState(previous);
      return true;
    });
    return () => handler.remove();
  }, [state]);
  return (
    <View style={{ flex: 1, backgroundColor: c.bg }}>
      <StatusBar barStyle={dark ? "light-content" : "dark-content"} />
      <ScrollView
        key={tab + ":" + detail}
        contentContainerStyle={{
          width: "100%",
          maxWidth: 730,
          alignSelf: "center",
          padding: 18,
          gap: 16,
          paddingBottom: 32,
        }}
        keyboardShouldPersistTaps="handled"
      >
        <View
          style={{
            flexDirection: "row",
            alignItems: "center",
            gap: 10,
            flexWrap: "wrap",
          }}
        >
          <Image
            source={require("../assets/icon.png")}
            style={{ height: 38, width: 38 }}
          />
          <Text
            style={{
              color: c.text,
              fontWeight: "700",
              fontSize: 18,
              flexGrow: 1,
            }}
          >
            GuardianEye
          </Text>
          <Action title="Sign out" onPress={logout} />
        </View>
        {detail ? (
          <Action title={"‹ Back to " + tab} onPress={() => open(tab)} />
        ) : null}
        <Label kind="title">{tab}</Label>
        <Content gateway={gateway} tab={tab} detail={detail} open={open} />
      </ScrollView>
      <View
        style={{
          borderTopWidth: 1,
          borderColor: c.line,
          backgroundColor: c.card,
        }}
      >
        <ScrollView
          horizontal
          showsHorizontalScrollIndicator={false}
          contentContainerStyle={{ flexGrow: 1 }}
        >
          {tabs.map((name) => {
            const selected = tab === name;
            const color = selected ? c.accent : c.muted;
            return (
              <Pressable
                key={name}
                accessibilityRole="tab"
                accessibilityLabel={name}
                accessibilityState={{ selected }}
                onPress={() => open(name)}
                style={{
                  minHeight: 68,
                  minWidth: Math.max(width / 5, 56 * fontScale),
                  flexGrow: 1,
                  paddingVertical: 9,
                  gap: 5,
                  alignItems: "center",
                  borderTopWidth: 3,
                  borderTopColor: selected ? c.accent : "transparent",
                }}
              >
                <Svg width={22} height={22} viewBox="0 0 24 24">
                  <Path
                    d={paths[name]}
                    stroke={color}
                    fill="none"
                    strokeWidth={1.8}
                    strokeLinejoin="round"
                    strokeLinecap="round"
                  />
                </Svg>
                <Text
                  style={{
                    fontWeight: selected ? "700" : "500",
                    fontSize: 12,
                    color,
                  }}
                >
                  {name}
                </Text>
              </Pressable>
            );
          })}
        </ScrollView>
      </View>
    </View>
  );
}
