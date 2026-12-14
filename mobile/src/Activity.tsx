import React, { useState } from "react";
import { Results } from "./Results";
import { Action, Label } from "./ui";
import { history } from "./history";
import type { Screen } from "./Workspace";
export function Activity({ gateway, open }: Screen) {
  const [denials, setDenials] = useState(false);
  if (!gateway.has("get_health_access_log"))
    return (
      <Label>
        No activity sources available. Check your gateway permissions.
      </Label>
    );
  return (
    <>
      <Label>
        Health record access for you and children under your guardianship. The
        most recent 50 events appear first.
      </Label>
      <Action
        title={denials ? "Show all access" : "Show denied attempts only"}
        onPress={() => setDenials(!denials)}
      />
      <Results
        key={String(denials)}
        gateway={gateway}
        tool="get_health_access_log"
        args={{ limit: 50 }}
        title={denials ? "Health / Denied" : "Health / Access history"}
        project={(data) => history(data, denials)}
        filterable
        limit={10}
      />
      <Action title="Review sharing" onPress={() => open("Household", "")} />
    </>
  );
}
