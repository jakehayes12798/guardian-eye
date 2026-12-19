import { MonitorSignal } from "./Authority";
import React, { useEffect, useRef, useState } from "react";
import { View } from "react-native";
import { dashboard, people } from "./dashboard";
import { Results } from "./Results";
import { Label, Action } from "./ui";
import { loadPin, storePin } from "./preferences";
import type { Screen } from "./Workspace";

export function Home({ gateway, member, open }: Screen) {
  const [household, setHousehold] = useState(false);
  const [pins, setPins] = useState<
    Partial<Record<"personal" | "household", string>>
  >({});
  const [warning, setWarning] = useState("");
  const [saving, setSaving] = useState(false);
  const pending = useRef(false);
  const perspective = household ? "household" : "personal";
  const first = pins[perspective];
  const cards = dashboard(gateway, household).sort(
    (a, b) => Number(b.tool === first) - Number(a.tool === first),
  );

  useEffect(() => {
    if (!member) return;
    let active = true;
    void Promise.all([loadPin(member, false), loadPin(member, true)]).then(
      ([personal, householdPin]) => {
        if (active) setPins({ personal, household: householdPin });
      },
      () => {
        if (active) {
          setPins({ personal: "", household: "" });
          setWarning(
            "Saved Home pins couldn’t be loaded. You can choose a pin again.",
          );
        }
      },
    );
    return () => {
      active = false;
    };
  }, [member]);

  async function pin(tool: string) {
    if (!member || pending.current) return;
    const next = first === tool ? "" : tool;
    pending.current = true;
    setSaving(true);
    setWarning("");
    try {
      await storePin(member, household, next);
      setPins((previous) => ({ ...previous, [perspective]: next }));
    } catch {
      setWarning("Your Home pin couldn’t be saved on this device. Try again.");
    } finally {
      pending.current = false;
      setSaving(false);
    }
  }

  return (
    <>
      <View style={{ flexDirection: "row", flexWrap: "wrap", gap: 8 }}>
        <Action
          title="Personal"
          selected={!household}
          onPress={() => setHousehold(false)}
        />
        <Action
          title="Household overview"
          selected={household}
          onPress={() => setHousehold(true)}
        />
      </View>
      <Label>
        {household
          ? "People and pets you can see with your current access."
          : "Your upcoming reminders and latest account snapshots."}
      </Label>
      {!household && (
        <MonitorSignal
          gateway={gateway}
          review={() => open("Household", "Automation")}
        />
      )}
      {!!warning && <Label kind="alert">{warning}</Label>}
      {!cards.length && (
        <Label>
          There are no {perspective} dashboard cards with your current access.
        </Label>
      )}
      {!cards.length && (
        <Action title="Browse Lenses" primary onPress={() => open("Lenses")} />
      )}
      {cards.map((card) => (
        <Results
          key={card.tool}
          {...card}
          gateway={gateway}
          limit={3}
          title={card.title}
        >
          {first === card.tool && (
            <Label kind="caption">Pinned to the top</Label>
          )}
          <Action
            title={people.includes(card) ? "View sharing" : "Open " + card.lens}
            primary
            onPress={() =>
              people.includes(card)
                ? open("Household", "Sharing")
                : open("Lenses", card.lens)
            }
          />
          {!!member && (cards.length > 1 || first === card.tool) && (
            <Action
              title={
                saving
                  ? "Saving pin…"
                  : first === card.tool
                    ? "Unpin this card"
                    : "Pin to top"
              }
              accessibilityLabel={
                (first === card.tool ? "Unpin " : "Pin ") + card.title
              }
              disabled={saving || first === undefined}
              onPress={() => pin(card.tool)}
            />
          )}
        </Results>
      ))}
    </>
  );
}
