import React, { useState } from "react";
import {
  Pressable,
  Text,
  TextInput,
  type TextInputProps,
  View,
  useColorScheme,
} from "react-native";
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
        borderRadius: 16,
        padding: 14,
        gap: 8,
      }}
    >
      {children}
    </View>
  );
}

type LabelKind =
  "title" | "heading" | "subheading" | "caption" | "body" | "alert" | "status";
export function Label({
  children,
  kind = "body",
}: Children & { kind?: LabelKind }) {
  const c = usePalette();
  const heading =
    kind === "title" || kind === "heading" || kind === "subheading";
  return (
    <Text
      accessibilityRole={
        heading ? "header" : kind === "alert" ? "alert" : undefined
      }
      accessibilityLiveRegion={
        kind === "alert" || kind === "status" ? "polite" : undefined
      }
      style={{
        fontSize:
          kind === "title"
            ? 32
            : kind === "heading"
              ? 20
              : kind === "caption"
                ? 14
                : 16,
        fontWeight: heading ? "700" : kind === "caption" ? "600" : "400",
        color:
          kind === "alert"
            ? c.alert
            : kind === "caption"
              ? c.bronze
              : kind === "body"
                ? c.muted
                : c.text,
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
  destructive = false,
  disabled = false,
  selected,
  expanded,
  accessibilityLabel,
}: {
  title: string;
  onPress: () => void;
  primary?: boolean;
  destructive?: boolean;
  disabled?: boolean;
  selected?: boolean;
  expanded?: boolean;
  accessibilityLabel?: string;
}) {
  const c = usePalette();
  const filled = primary && !destructive;
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={accessibilityLabel}
      accessibilityState={{ disabled, selected, expanded }}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => ({
        alignSelf: "flex-start",
        maxWidth: "100%",
        minHeight: 48,
        minWidth: 48,
        paddingHorizontal: 12,
        paddingVertical: 8,
        justifyContent: "center",
        borderRadius: 10,
        borderWidth: destructive || selected ? 1 : 0,
        borderColor: destructive ? c.alert : c.accent,
        backgroundColor: filled
          ? c.button
          : pressed || selected
            ? c.bg
            : "transparent",
        opacity: disabled || (filled && pressed) ? 0.65 : 1,
      })}
    >
      <Text
        style={{
          color: filled ? c.onButton : destructive ? c.alert : c.accent,
          fontWeight: "600",
          fontSize: 16,
        }}
      >
        {title}
      </Text>
    </Pressable>
  );
}

export function Field({
  label,
  invalid = false,
  ...props
}: TextInputProps & { label: string; invalid?: boolean }) {
  const c = usePalette();
  const [focused, setFocused] = useState(false);
  return (
    <View style={{ gap: 5 }}>
      <Label>{label}</Label>
      <TextInput
        {...props}
        accessibilityLabel={label}
        accessibilityState={{ disabled: props.editable === false }}
        onFocus={() => setFocused(true)}
        onBlur={() => setFocused(false)}
        placeholderTextColor={c.muted}
        style={{
          color: c.text,
          backgroundColor: props.editable === false ? c.bg : c.card,
          minHeight: 48,
          fontSize: 16,
          paddingHorizontal: 12,
          paddingVertical: 8,
          borderRadius: 9,
          borderWidth: 2,
          borderColor: invalid ? c.alert : focused ? c.accent : c.field,
        }}
      />
    </View>
  );
}
