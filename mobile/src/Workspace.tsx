import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import {
  BackHandler,
  Image,
  Pressable,
  ScrollView,
  Text,
  View,
  useWindowDimensions,
} from "react-native";
import Svg, { Path } from "react-native-svg";
import type { Gateway } from "./gateway";
import {
  back,
  destination,
  follow,
  initial,
  navigate,
  tabs,
  type Navigation,
  type Tab,
} from "./navigation";
import { ScreenSession } from "./workspaceState";
import { Action, Label, usePalette } from "./ui";
import { Ask } from "./Ask";
import { Household } from "./Household";
import { Activity } from "./Activity";
import { Home } from "./Home";
import { Lenses } from "./Lenses";

const paths: Record<Tab, string> = {
  Home: "M3 10 12 3l9 7v11h-6v-7H9v7H3Z",
  Lenses: "M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z",
  Ask: "M4 4h16v13H9l-5 4ZM8 9h8m-8 4h5",
  Activity: "M2 12h5l3-8 4 16 3-8h5",
  Household:
    "M15 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM3 21a8 7 0 0 1 16 0M18 5q5 4 0 7m1 3q3 1 3 6",
};
export type WorkspaceProps = {
  gateway: Gateway;
  member: string;
  revision: number;
  ready: boolean;
  logout: () => void;
};
export type Screen = {
  gateway: Gateway;
  member?: string;
  tab: Tab;
  detail?: string;
  open: (tab: Tab, detail?: string) => void;
  scrollToTop?: () => void;
};
const Screens = { Ask, Household, Activity, Home, Lenses };
type Route = Pick<Screen, "tab" | "detail">;
const routeKey = (route: Route) => route.tab + ":" + (route.detail ?? "");

function Page({
  visible,
  revision,
  screen,
}: {
  visible: boolean;
  revision: number;
  screen: Screen;
}) {
  const scroll = useRef<React.ComponentRef<typeof ScrollView>>(null);
  const position = useRef(0);
  const restore = useRef<number | undefined>(undefined);
  const viewport = useRef(0);
  const content = useRef(0);

  function restorePosition() {
    if (
      restore.current === undefined ||
      content.current - viewport.current < restore.current
    )
      return;
    scroll.current?.scrollTo({ y: restore.current, animated: false });
    restore.current = undefined;
  }

  useLayoutEffect(() => {
    if (!visible || !position.current) return;
    restore.current = position.current;
    const frame = requestAnimationFrame(restorePosition);
    return () => cancelAnimationFrame(frame);
  }, [visible, revision]);
  const Content = Screens[screen.tab];
  return (
    <ScreenSession.Provider value={{ ready: visible, revision }}>
      <ScrollView
        ref={scroll}
        style={{ flex: 1, display: visible ? "flex" : "none" }}
        importantForAccessibility={visible ? "auto" : "no-hide-descendants"}
        accessibilityElementsHidden={!visible}
        onLayout={(event) => {
          viewport.current = event.nativeEvent.layout.height;
        }}
        onContentSizeChange={(_, height) => {
          content.current = height;
          if (visible) restorePosition();
        }}
        onScrollBeginDrag={() => {
          restore.current = undefined;
        }}
        onScroll={(event) => {
          if (visible && restore.current === undefined)
            position.current = event.nativeEvent.contentOffset.y;
        }}
        scrollEventThrottle={16}
        keyboardShouldPersistTaps="handled"
        contentContainerStyle={{
          width: "100%",
          maxWidth: 730,
          alignSelf: "center",
          padding: 16,
          gap: 14,
          paddingBottom: 32,
        }}
      >
        <Content
          {...screen}
          scrollToTop={() => {
            restore.current = undefined;
            position.current = 0;
            scroll.current?.scrollTo({ y: 0, animated: false });
          }}
        />
      </ScrollView>
    </ScreenSession.Provider>
  );
}

function route(state: Navigation): Route {
  return { tab: state.tab, detail: state.detail[state.tab] || undefined };
}

export function Workspace({
  gateway,
  member,
  revision,
  ready,
  logout,
}: WorkspaceProps) {
  const [state, setState] = useState(initial);
  const [visited, setVisited] = useState<Route[]>([]);
  const c = usePalette();
  const { width, fontScale } = useWindowDimensions();
  const current = route(state);
  const key = routeKey(current);
  const previous = back(state);
  const wrapped = width / fontScale < 345;
  const groups = wrapped ? [tabs.slice(0, 3), tabs.slice(3)] : [tabs];

  useEffect(() => {
    setVisited((routes) =>
      routes.some((item) => routeKey(item) === key)
        ? routes
        : [...routes, current],
    );
  }, [key]);

  function open(tab: Tab, detail?: string) {
    setState((before) => follow(before, tab, detail));
  }

  useEffect(() => {
    if (!ready) return;
    const handler = BackHandler.addEventListener("hardwareBackPress", () => {
      if (!previous) return false;
      setState(previous);
      return true;
    });
    return () => handler.remove();
  }, [previous, ready]);

  const pages = visited.some((item) => routeKey(item) === key)
    ? visited
    : [...visited, current];
  return (
    <View
      style={{
        flex: 1,
        display: ready ? "flex" : "none",
        backgroundColor: c.bg,
      }}
      importantForAccessibility={ready ? "auto" : "no-hide-descendants"}
      accessibilityElementsHidden={!ready}
    >
      <View
        style={{
          backgroundColor: c.card,
          borderBottomWidth: 1,
          borderColor: c.line,
          paddingHorizontal: 16,
          paddingVertical: 4,
        }}
      >
        <View
          style={{
            flexDirection: "row",
            alignItems: "center",
            flexWrap: "wrap",
            columnGap: 8,
          }}
        >
          <Image
            accessible={false}
            source={require("../assets/icon.png")}
            style={{ height: 30, width: 30, borderRadius: 8 }}
          />
          <View style={{ flexGrow: 1, flexShrink: 1 }}>
            <Label kind="heading">{destination(state)}</Label>
          </View>
          <Action title="Sign out" onPress={logout} />
        </View>
        {!!previous && (state.source || current.detail) && (
          <Action
            title={"‹ Back to " + destination(previous)}
            accessibilityLabel={"Back to " + destination(previous)}
            onPress={() => setState(previous)}
          />
        )}
      </View>
      {pages.map((page) => (
        <Page
          key={routeKey(page)}
          visible={ready && routeKey(page) === key}
          revision={revision}
          screen={{ ...page, gateway, member, open }}
        />
      ))}
      <View
        accessibilityRole="tablist"
        style={{
          borderTopWidth: 1,
          borderColor: c.line,
          backgroundColor: c.card,
        }}
      >
        {groups.map((group) => (
          <View key={group[0]} style={{ flexDirection: "row" }}>
            {group.map((name) => {
              const selected = current.tab === name;
              const color = selected ? c.accent : c.muted;
              return (
                <Pressable
                  key={name}
                  accessibilityRole="tab"
                  accessibilityLabel={name}
                  accessibilityState={{ selected }}
                  onPress={() => setState((before) => navigate(before, name))}
                  style={({ pressed }) => ({
                    minHeight: 48,
                    minWidth: 48,
                    flex: 1,
                    paddingVertical: 5,
                    paddingHorizontal: 3,
                    gap: 2,
                    alignItems: "center",
                    justifyContent: "center",
                    borderTopWidth: 2,
                    borderTopColor: selected ? c.accent : "transparent",
                    backgroundColor: selected || pressed ? c.bg : c.card,
                  })}
                >
                  {!wrapped && (
                    <Svg width={19} height={19} viewBox="0 0 24 24">
                      <Path
                        d={paths[name]}
                        stroke={color}
                        fill="none"
                        strokeWidth={1.8}
                        strokeLinejoin="round"
                        strokeLinecap="round"
                      />
                    </Svg>
                  )}
                  <Text
                    style={{
                      textAlign: "center",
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
          </View>
        ))}
      </View>
    </View>
  );
}
