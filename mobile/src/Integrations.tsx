import React, { useState } from "react";
import { object, rows, type Gateway } from "./gateway";
import { connections, healthPortals, type HealthPortal } from "./handoffs";
import { Handoff } from "./Handoff";
import { Results } from "./Results";
import { Action, Label } from "./ui";

function ChooseProvider({
  gateway,
  portal,
}: {
  gateway: Gateway;
  portal: HealthPortal;
}) {
  const [choosing, setChoosing] = useState(false);
  if (!choosing)
    return (
      <Action
        title={"Choose provider for " + portal.title}
        onPress={() => setChoosing(true)}
      />
    );
  return (
    <>
      <Results
        gateway={gateway}
        tool="list_health_providers"
        title={"Choose a household provider for " + portal.title}
        project={(data) =>
          rows(object(data).providers).flatMap((row) => {
            if (typeof row.name !== "string" || !row.name.trim()) return [];
            return [
              {
                title: row.name,
                detail: "Connect only if this provider matches your portal.",
                action: (
                  <Handoff
                    gateway={gateway}
                    kind="portal"
                    portal={portal}
                    provider={row.name}
                    title={"Sign in for " + row.name}
                  />
                ),
              },
            ];
          })
        }
      >
        <Label>
          Ask the home server operator to register your provider if it is
          missing.
        </Label>
      </Results>
      <Action title="Back to portal" onPress={() => setChoosing(false)} />
    </>
  );
}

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
                action: <ChooseProvider gateway={gateway} portal={portal} />,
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
