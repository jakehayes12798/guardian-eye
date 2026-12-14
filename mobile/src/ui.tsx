import React from "react";
import { Pressable, Text, View, useColorScheme } from "react-native";

const dark = {
  bg: "#101e30",
  card: "#1a2c42",
  text: "#f5f9fe",
  muted: "#bbcadd",
  accent: "#83e3d6",
  bronze: "#f7c27d",
  line: "#364b64",
  button: "#86e0d4",
  onButton: "#0d2831",
};
const light = {
  bg: "#f4f6f8",
  card: "#ffffff",
  text: "#13263e",
  muted: "#465d75",
  accent: "#006c69",
  bronze: "#854a13",
  line: "#d8e0e7",
  button: "#116860",
  onButton: "#ffffff",
};
export function usePalette() {
  return useColorScheme() === "dark" ? dark : light;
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
