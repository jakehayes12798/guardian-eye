import React from "react";
import type { Gateway } from "./gateway";
import { connections } from "./handoffs";
import { Handoff } from "./Handoff";
import { Results } from "./Results";
import { Label } from "./ui";

export function Integrations({ gateway }: { gateway: Gateway }) {
  return (
    <>
      <Label kind="heading">Integrations</Label>
      <Results
        gateway={gateway}
        title="My bank connections"
        tool="list_plaid_connections"
        args={{ person: "me" }}
        project={(data) =>
          connections(data, true).map((row) => ({
            ...row,
            action: row.reconnect ? (
              <Handoff
                gateway={gateway}
                kind="bank"
                title={"Reconnect " + row.title}
                item={row.reconnect}
              />
            ) : null,
          }))
        }
      >
        <Handoff gateway={gateway} kind="bank" title="Connect a bank" />
      </Results>
      <Results
        gateway={gateway}
        title="Authorized Health connections"
        tool="list_health_providers"
        project={(data) => connections(data, false)}
      />
    </>
  );
}
