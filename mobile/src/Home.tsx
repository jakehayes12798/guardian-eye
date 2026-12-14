import { MonitorSignal } from "./Authority";
import React, { useState } from "react";
import { dashboard, people } from "./dashboard";
import { Results } from "./Results";
import { Label, Action } from "./ui";
import type { Screen } from "./Workspace";

export function Home({ gateway, open }: Screen) {
  const [household, setHousehold] = useState(false);
  const [first, setFirst] = useState("");
  const cards = dashboard(gateway, household).sort(
    (a, b) => Number(b.tool === first) - Number(a.tool === first),
  );
  return (
    <>
      <Label kind="caption">
        {household ? "Household overview" : "Personal overview"}
      </Label>
      <Label>
        {household
          ? "Only people and pets returned by your gateway appear here. Check the relationship on each record."
          : "Your next reminders and latest account snapshots."}
      </Label>
      <Action
        title={household ? "Return to personal" : "View household"}
        onPress={() => setHousehold(!household)}
      />
      {!household && (
        <MonitorSignal gateway={gateway} review={() => open("Household", "")} />
      )}
      {!cards.length && (
        <Label>
          No dashboard cards available. Check the Lenses tab for other supported
          views.
        </Label>
      )}
      {cards.map((card) => (
        <Results
          key={card.tool}
          {...card}
          gateway={gateway}
          limit={3}
          title={card.lens + " / " + card.title}
        >
          <Action
            title={people.includes(card) ? "View sharing" : "Open " + card.lens}
            onPress={() =>
              people.includes(card)
                ? open("Household", "")
                : open("Lenses", card.lens)
            }
          />
          {cards.length > 1 && (
            <Action
              title={first === card.tool ? "Unpin" : "Pin first"}
              onPress={() => setFirst(first === card.tool ? "" : card.tool)}
            />
          )}
        </Results>
      ))}
    </>
  );
}
