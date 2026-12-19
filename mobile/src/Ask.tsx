import React, { useEffect, useRef, useState } from "react";
import { AccessibilityInfo, Keyboard } from "react-native";
import { Action, Card, Field, Label } from "./ui";
import { Results } from "./Results";
import { questions } from "./questions";
import type { Screen } from "./Workspace";

export function Ask({ gateway, detail, open, scrollToTop }: Screen) {
  const [query, setQuery] = useState("");
  const [history, setHistory] = useState<string[]>([]);
  const [current, setCurrent] = useState<string>();
  const [pending, setPending] = useState<string>();
  const waiting = useRef<string | undefined>(undefined);
  const all = questions(gateway, detail);
  const choices = questions(gateway, detail, query);
  const recent = history.flatMap((tool) =>
    all.filter((item) => item.tool === tool),
  );
  const pendingAvailable = !pending || gateway.has(pending);
  useEffect(() => {
    if (!pendingAvailable) {
      waiting.current = undefined;
      setPending(undefined);
    }
  }, [pendingAvailable]);

  function choose(item: (typeof all)[number]) {
    if (waiting.current) return;
    const seen = history.includes(item.tool);
    Keyboard.dismiss();
    if (!seen) {
      waiting.current = item.tool;
      setPending(item.tool);
      setHistory((previous) => [item.tool, ...previous]);
    }
    setCurrent(item.tool);
    scrollToTop?.();
    AccessibilityInfo.announceForAccessibility(
      seen ? "Answer at the top of Ask." : "Loading answer at the top of Ask.",
    );
  }

  return (
    <>
      {recent.map((item) => (
        <Results
          key={item.tool}
          gateway={gateway}
          {...item}
          visible={current === item.tool}
          title={item.prompt}
          limit={5}
          onSettled={() => {
            if (waiting.current === item.tool) {
              waiting.current = undefined;
              setPending(undefined);
            }
          }}
        >
          <Label kind="caption">Facts retrieved from {item.lens}</Label>
          <Action
            title={"Open " + item.lens}
            onPress={() => open("Lenses", item.lens)}
          />
        </Results>
      ))}
      <Card>
        <Label kind="heading">Guided questions</Label>
        <Label>
          Choose a question to retrieve facts you have access to. No message is
          sent to an AI provider.
        </Label>
        {all.length ? (
          <>
            <Field
              label="Filter guided questions"
              value={query}
              onChangeText={setQuery}
              autoCorrect={false}
            />
            {!!query && (
              <Action title="Clear search" onPress={() => setQuery("")} />
            )}
            {!choices.length && (
              <Label kind="status">
                No questions match. Clear the search to see available questions.
              </Label>
            )}
            {choices.map((item) => (
              <Action
                key={item.tool}
                title={item.prompt}
                selected={current === item.tool}
                disabled={!!pending}
                onPress={() => choose(item)}
              />
            ))}
          </>
        ) : (
          <>
            <Label>
              No guided questions are available{" "}
              {detail ? "for this Lens" : "with your current access"}.
            </Label>
            <Action
              title={detail ? "See all guided questions" : "Browse Lenses"}
              onPress={() => (detail ? open("Ask") : open("Lenses"))}
            />
          </>
        )}
      </Card>
      {!!recent.length && (
        <Card>
          <Label kind="heading">Recent questions</Label>
          {recent.map((item) => (
            <Action
              key={item.tool}
              title={item.prompt}
              accessibilityLabel={"Read answer: " + item.prompt}
              selected={current === item.tool}
              disabled={!!pending}
              onPress={() => choose(item)}
            />
          ))}
        </Card>
      )}
    </>
  );
}
