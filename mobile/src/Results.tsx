import React, { useEffect, useRef, useState } from "react";
import { View } from "react-native";
import { loadQuery, matchesResult, type Snapshot } from "./query";
import { type Arguments, type Gateway, message } from "./gateway";
import { Action, Card, Field, Label, usePalette } from "./ui";
import { useScreenSession } from "./workspaceState";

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
  emptyMessage?: string;
  project: (data: unknown) => Item[];
  limit?: number;
  filterable?: boolean;
  refreshToken?: number;
  retainOnRefresh?: boolean;
  visible?: boolean;
  onSettled?: () => void;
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
  emptyMessage = "No records are available in this view.",
  project,
  limit,
  filterable,
  children,
  refreshToken = 0,
  retainOnRefresh = true,
  visible = true,
  onSettled,
}: Props) {
  const c = usePalette();
  const { ready, revision } = useScreenSession();
  const [filter, setFilter] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [expanded, setExpanded] = useState(false);
  const [snapshot, setSnapshot] = useState<
    Snapshot<unknown> & { revision: number; refreshToken: number }
  >({ error: "", revision: -1, refreshToken: -1 });
  const latest = useRef(snapshot);
  const completed = useRef<
    | { revision: number; refresh: number; token: number; gateway: Gateway }
    | undefined
  >(undefined);
  const settled = useRef(onSettled);
  settled.current = onSettled;
  const active = ready && visible;

  useEffect(() => {
    if (!active) return;
    const last = completed.current;
    if (
      last?.revision === revision &&
      last.refresh === refresh &&
      last.token === refreshToken &&
      last.gateway === gateway
    )
      return;
    const previous =
      retainOnRefresh &&
      latest.current.revision === revision &&
      last?.gateway === gateway
        ? latest.current
        : { error: "" };
    return loadQuery(
      () => gateway.call(tool, args),
      (data) => [data],
      (next) => {
        latest.current = { ...next, revision, refreshToken };
        setSnapshot(latest.current);
        if (!next.loading) {
          completed.current = {
            revision,
            refresh,
            token: refreshToken,
            gateway,
          };
          settled.current?.();
        }
      },
      previous,
    );
  }, [active, gateway, refresh, revision, refreshToken, retainOnRefresh]);

  const current =
    snapshot.revision === revision &&
    (retainOnRefresh || snapshot.refreshToken === refreshToken)
      ? snapshot
      : undefined;
  let items: Item[] | undefined;
  let error = current?.error;
  try {
    if (current?.items) items = project(current.items[0]);
  } catch (reason) {
    error = message(reason);
  }
  const loading = !error && (!items || current?.loading);
  const matching = items?.filter((item) => matchesResult(item, filter));
  const shown = matching?.slice(0, expanded ? undefined : limit);

  return (
    <View
      style={{ display: visible ? "flex" : "none" }}
      importantForAccessibility={visible ? "auto" : "no-hide-descendants"}
      accessibilityElementsHidden={!visible}
    >
      <Card>
        <Label kind="heading">{title}</Label>
        {error ? (
          <Label kind="alert">
            {title} couldn’t load. {error}
          </Label>
        ) : loading ? (
          <Label kind="status">
            {items ? "Refreshing " : "Loading "}
            {title}…
          </Label>
        ) : (
          current?.checkedAt && (
            <Label kind="caption">
              Checked {new Date(current.checkedAt).toLocaleTimeString()}
            </Label>
          )
        )}
        {filterable && (
          <>
            <Field
              label={"Filter " + title}
              value={filter}
              onChangeText={setFilter}
              autoCorrect={false}
            />
            {!!filter && (
              <Action
                title="Clear filter"
                accessibilityLabel={"Clear filter for " + title}
                onPress={() => setFilter("")}
              />
            )}
            {items && (
              <Label kind="caption">
                Searching {items.length} loaded{" "}
                {items.length === 1 ? "record" : "records"}.
              </Label>
            )}
          </>
        )}
        {items && !matching?.length && (
          <Label kind="status">
            {items.length
              ? "No matching records. Clear the filter to see all loaded records."
              : emptyMessage}
          </Label>
        )}
        {shown?.map((row, index) => (
          <View
            key={index}
            style={{
              gap: 4,
              borderTopWidth: 1,
              borderColor: c.line,
              paddingVertical: 9,
            }}
          >
            <Label kind="subheading">{row.title}</Label>
            {!!row.value && <Label kind="caption">{row.value}</Label>}
            {!!row.detail && <Label>{row.detail}</Label>}
            {row.action}
          </View>
        ))}
        {!!limit && !!matching && matching.length > limit && (
          <Action
            title={
              expanded ? "Show less" : "Show all (" + matching.length + ")"
            }
            expanded={expanded}
            onPress={() => setExpanded(!expanded)}
          />
        )}
        {children}
        <Action
          title={error ? "Try again" : "Refresh"}
          accessibilityLabel={
            (error ? "Try loading " : "Refresh ") +
            title +
            (error ? " again" : "")
          }
          disabled={!!loading}
          onPress={() => setRefresh((value) => value + 1)}
        />
      </Card>
    </View>
  );
}
