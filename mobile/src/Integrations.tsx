import React from "react";
import { type Gateway } from "./gateway";
import { connections, healthPortals } from "./handoffs";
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
        project={(data) =>
          connections(
            data,
            false,
            gateway.has("start_health_connection") &&
              gateway.has("list_connectable_health_systems"),
          )
        }
      />
      {gateway.has("start_health_connection") &&
        gateway.has("list_health_providers") && (
          <Results
            gateway={gateway}
            tool="list_connectable_health_systems"
            title="My patient portal sign-in"
            project={(data) =>
              healthPortals(data).map((portal) => ({
                ...portal,
                detail: "Review the requested access with your health system.",
                action: (
                  <Handoff
                    gateway={gateway}
                    kind="portal"
                    portal={portal}
                    title={"Sign in to " + portal.title}
                  />
                ),
              }))
            }
          >
            <Label>
              After signing in, refresh your Health connections above. Ask the
              home server operator to add a missing system.
            </Label>
          </Results>
        )}
    </>
  );
}
