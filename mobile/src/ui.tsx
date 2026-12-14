import React from "react";
import { Pressable, Text, View, useColorScheme } from "react-native";

import { chrome } from "./chrome";
export function usePalette() {
  return chrome(true, useColorScheme() === "dark").palette;
}
type Children = { children: React.ReactNode };
export function Card({ children }: Children) {
  const c = usePalette();
  return (
    <View
      style={{
        backgroundColor: c.card,
        borderColor: c.line,
        borderWidth: 1,
        borderRadius: 20,
        padding: 18,
        gap: 10,
        boxShadow: "0 2px 6px #09162a08",
      }}
    >
      {children}
    </View>
  );
}
export function Label({
  children,
  kind = "body",
}: Children & { kind?: "title" | "heading" | "caption" | "body" | "alert" }) {
  const c = usePalette();
  const heading = kind === "title" || kind === "heading";
  return (
    <Text
      accessibilityRole={
        heading ? "header" : kind === "alert" ? "alert" : undefined
      }
      style={{
        fontSize:
          kind === "title" ? 32 : heading ? 21 : kind === "caption" ? 14 : 16,
        fontWeight: heading ? "700" : kind === "caption" ? "600" : "400",
        letterSpacing: kind === "caption" ? 0.5 : 0,
        color:
          kind === "caption" ? c.bronze : kind === "body" ? c.muted : c.text,
      }}
    >
      {children}
    </Text>
  );
}
export function Action({
  title,
  onPress,
  primary = false,
  disabled = false,
}: {
  title: string;
  onPress: () => void;
  primary?: boolean;
  disabled?: boolean;
}) {
  const c = usePalette();
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityState={{ disabled }}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => ({
        minHeight: 48,
        paddingHorizontal: 14,
        paddingVertical: 10,
        alignItems: "center",
        justifyContent: "center",
        borderRadius: 14,
        borderColor: primary ? c.button : c.line,
        borderWidth: 1,
        backgroundColor: primary ? c.button : c.card,
        opacity: disabled || pressed ? 0.65 : 1,
      })}
    >
      <Text
        style={{
          color: primary ? c.onButton : c.accent,
          fontWeight: "600",
          fontSize: 16,
          textAlign: "center",
        }}
      >
        {title}
      </Text>
    </Pressable>
  );
}
