import React, { useState } from "react";
import { View } from "react-native";
import { Results } from "./Results";
import { Action, Label } from "./ui";
import { history } from "./history";
import type { Screen } from "./Workspace";

export function Activity({ gateway, open }: Screen) {
  const [denials, setDenials] = useState(false);
  if (!gateway.has("get_health_access_log"))
    return (
      <Label>
        No activity sources are available. Ask your home server operator to
        check your access.
      </Label>
    );
  return (
    <>
      <Label>
        Health record access for you and children under your guardianship. The
        most recent 50 events appear first.
      </Label>
      <View style={{ flexDirection: "row", flexWrap: "wrap", gap: 8 }}>
        <Action
          title="All events"
          selected={!denials}
          onPress={() => setDenials(false)}
        />
        <Action
          title="Denied attempts"
          selected={denials}
          onPress={() => setDenials(true)}
        />
      </View>
      <Results
        gateway={gateway}
        tool="get_health_access_log"
        args={{ limit: 50 }}
        title="Health access history"
        project={(data) => history(data, denials)}
        emptyMessage={
          denials
            ? "No denied attempts in the latest 50 access events."
            : "No Health access events to show."
        }
        filterable
        limit={10}
      />
      <Action
        title="Review sharing"
        onPress={() => open("Household", "Sharing")}
      />
    </>
  );
}
