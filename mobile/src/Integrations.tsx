import React, { useState } from "react";
import { type Gateway } from "./gateway";
import { connections, healthPortals } from "./handoffs";
import { Handoff, type HandoffTarget } from "./Handoff";
import { Results } from "./Results";
import { Action, Label } from "./ui";

type Flow = HandoffTarget & { title: string };

export function Integrations({
  gateway,
  scrollToTop,
}: {
  gateway: Gateway;
  scrollToTop?: () => void;
}) {
  const [flow, setFlow] = useState<Flow>();
  const [checked, setChecked] = useState(0);
  const canStartBank = gateway.has("start_plaid_link");
  const canReadBank = gateway.has("list_plaid_connections");
  const canReadHealth = gateway.has("list_health_providers");
  const canStartPortal =
    canReadHealth &&
    gateway.has("start_health_connection") &&
    gateway.has("list_connectable_health_systems");

  function start(next: Flow) {
    setFlow(next);
    scrollToTop?.();
  }

  return (
    <>
      {flow && (
        <Handoff
          key={flow.kind + ":" + flow.title}
          gateway={gateway}
          {...flow}
          initialConfirm
          dismiss={() => setFlow(undefined)}
          onChecked={() => setChecked((count) => count + 1)}
        />
      )}
      {!canReadBank && !canReadHealth && !canStartBank && (
        <Label>
          Connection tools aren’t available with your current access. Ask the
          person who manages your home server for help.
        </Label>
      )}
      {canStartBank && !flow && (
        <Action
          title="Connect a bank"
          primary
          onPress={() => start({ kind: "bank", title: "Connect a bank" })}
        />
      )}
      <Results
        gateway={gateway}
        title="My bank connections"
        tool="list_plaid_connections"
        args={{ person: "me" }}
        refreshToken={checked}
        emptyMessage="No banks are connected for this account."
        project={(data) =>
          connections(data, true, canStartBank).map((row) => ({
            ...row,
            action:
              row.reconnect && !flow ? (
                <Action
                  title={"Reconnect " + row.title}
                  onPress={() =>
                    start({
                      kind: "bank",
                      item: row.reconnect,
                      title: "Reconnect " + row.title,
                    })
                  }
                />
              ) : null,
          }))
        }
      />
      <Results
        gateway={gateway}
        title="Authorized Health connections"
        tool="list_health_providers"
        refreshToken={checked}
        emptyMessage="No Health connections are visible with your current access."
        project={(data) => connections(data, false)}
      />
      {canStartPortal && (
        <Results
          gateway={gateway}
          tool="list_connectable_health_systems"
          title="Patient portal sign-in"
          emptyMessage="No patient portals are available. Ask your home server operator to check the portal setup."
          project={(data) =>
            healthPortals(data).map((portal) => ({
              ...portal,
              detail:
                "Review the access request with your health system in the browser.",
              action: !flow && (
                <Action
                  title={"Sign in to " + portal.title}
                  onPress={() =>
                    start({
                      kind: "portal",
                      portal,
                      title: "Sign in to " + portal.title,
                    })
                  }
                />
              ),
            }))
          }
        />
      )}
    </>
  );
}
