import React, { useState } from "react";
import { TextInput } from "react-native";
import { Action, Card, Label, usePalette } from "./ui";
import { Results } from "./Results";
import { questions } from "./questions";
import type { Screen } from "./Workspace";

export function Ask({ gateway, detail, open }: Screen) {
  const c = usePalette();
  const [query, setQuery] = useState("");
  const [history, setHistory] = useState<string[]>([]);
  const choices = questions(gateway, detail, query);
  const current = questions(gateway, detail).find(
    (item) => item.tool === history[0],
  );
  return (
    <>
      <Label kind="heading">
        {detail ? "Ask about " + detail : "Ask GuardianEye"}
      </Label>
      <Label>
        Choose a question to retrieve facts from a Lens. These guided answers
        use your current access. No message is sent to an AI provider.
      </Label>
      {current && (
        <Results
          key={history.length}
          gateway={gateway}
          {...current}
          title={current.prompt}
          limit={5}
        >
          <Label kind="caption">
            Retrieved facts · {current.lens} / {current.tool}
          </Label>
          <Action
            title={"Open " + current.lens}
            onPress={() => open("Lenses", current.lens)}
          />
        </Results>
      )}
      <Card>
        <TextInput
          value={query}
          onChangeText={setQuery}
          placeholder="Find a question"
          accessibilityLabel="Find a question"
          placeholderTextColor={c.muted}
          style={{ minHeight: 48, color: c.text, fontSize: 17 }}
          autoCorrect={false}
        />
        {!choices.length && (
          <Label>
            No matching questions. Try “pets”, “health” or “balances”.
          </Label>
        )}
        {choices.map((item) => (
          <Action
            key={item.tool}
            title={item.prompt}
            onPress={() => {
              setHistory((h) => [item.tool, ...h]);
              setQuery("");
            }}
          />
        ))}
      </Card>
      {history.length > 0 && (
        <Card>
          <Label kind="caption">This conversation</Label>
          {history.slice(0, 10).map((tool, i) => (
            <Label key={i}>
              {
                questions(gateway, detail).find((item) => item.tool === tool)
                  ?.prompt
              }
            </Label>
          ))}
          <Action
            title="New conversation"
            onPress={() => {
              setHistory([]);
              setQuery("");
            }}
          />
        </Card>
      )}
    </>
  );
}
