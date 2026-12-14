import React, { useEffect, useState } from "react";
import { ActivityIndicator, TextInput, View } from "react-native";
import { message, type Arguments, type Gateway } from "./gateway";
import { Action, Card, Label, usePalette } from "./ui";

export type Item = {
  title: string;
  detail: string;
  value?: string;
  action?: React.ReactNode;
};
type Props = {
  gateway: Gateway;
  tool: string;
  title: string;
  args?: Arguments;
  project: (data: unknown) => Item[];
  limit?: number;
  filterable?: boolean;
  children?: React.ReactNode;
};
export function Results(props: Props) {
  const key = JSON.stringify([props.tool, props.args]);
  return props.gateway.has(props.tool) ? <Query key={key} {...props} /> : null;
}
function Query({
  gateway,
  tool,
  title,
  args,
  project,
  limit,
  filterable,
  children,
}: Props) {
  const c = usePalette();
  const [filter, setFilter] = useState("");
  const [items, setItems] = useState<Item[]>();
  const [error, setError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [expanded, setExpanded] = useState(false);
  useEffect(() => {
    let live = true;
    function load() {
      setError("");
      setItems(undefined);
      gateway
        .call(tool, args)
        .then((data) => {
          if (live) setItems(project(data));
        })
        .catch((reason) => {
          if (live) setError(message(reason));
        });
    }
    load();
    return () => {
      live = false;
    };
  }, [gateway, refresh]);
  const matching = items?.filter((item) =>
    (item.title + " " + item.detail)
      .toLowerCase()
      .includes(filter.trim().toLowerCase()),
  );
  const shown = matching?.slice(0, expanded ? undefined : limit);
  return (
    <Card>
      <Label kind="caption">{title}</Label>
      {error ? (
        <Label kind="alert">{error}</Label>
      ) : !items ? (
        <ActivityIndicator
          accessibilityLabel={"Loading " + title}
          color={c.accent}
        />
      ) : (
        <>
          {filterable && items.length > 1 && (
            <TextInput
              accessibilityLabel={"Filter " + title}
              placeholder="Filter results"
              placeholderTextColor={c.muted}
              value={filter}
              onChangeText={setFilter}
              autoCorrect={false}
              style={{
                minHeight: 48,
                padding: 12,
                borderRadius: 12,
                borderWidth: 1,
                borderColor: c.line,
                color: c.text,
                fontSize: 16,
              }}
            />
          )}
          {!matching?.length && (
            <Label>
              {items.length ? "No matching items." : "No items to show."}
            </Label>
          )}
          {shown?.map((row, index) => (
            <View
              key={index}
              style={{
                gap: 4,
                borderTopWidth: 1,
                borderColor: c.line,
                paddingVertical: 10,
              }}
            >
              <Label kind="heading">{row.title}</Label>
              {!!row.value && <Label kind="caption">{row.value}</Label>}
              <Label>{row.detail}</Label>
              {row.action}
            </View>
          ))}
          {limit && matching && matching.length > limit ? (
            <Action
              title={
                expanded ? "Show less" : "Show all (" + matching.length + ")"
              }
              onPress={() => setExpanded(!expanded)}
            />
          ) : null}
        </>
      )}
      {children}
      <Action
        title={error ? "Try again" : "Refresh"}
        disabled={!error && !items}
        onPress={() => setRefresh(refresh + 1)}
      />
    </Card>
  );
}
