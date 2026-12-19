import React from "react";
import { Handoff } from "./Handoff";
import { available } from "./lensViews";
import { Results } from "./Results";
import { Action, Card, Label } from "./ui";
import type { Screen } from "./Workspace";

export function Lenses({ gateway, detail, open }: Screen) {
  const options = available(gateway);
  if (!options.length)
    return (
      <Label>
        No Lenses are available with your current access. Ask your home server
        operator to check your account.
      </Label>
    );
  if (!detail)
    return (
      <>
        {[...new Set(options.map((view) => view.lens))].map((lens) => (
          <Card key={lens}>
            <Action
              title={"Open " + lens}
              primary
              accessibilityLabel={
                "Open " +
                lens +
                ". " +
                options
                  .filter((view) => view.lens === lens)
                  .map((view) => view.title)
                  .join(". ")
              }
              onPress={() => open("Lenses", lens)}
            />
            <Label>
              {options
                .filter((view) => view.lens === lens)
                .map((view) => view.title)
                .join(" • ")}
            </Label>
          </Card>
        ))}
      </>
    );

  const sections = options.filter((view) => view.lens === detail);
  return (
    <>
      {!sections.length && (
        <Label>
          This Lens is unavailable with your current access. Return to Lenses to
          see what you can open.
        </Label>
      )}
      {sections.map((view) => (
        <Results
          key={view.tool}
          gateway={gateway}
          {...view}
          filterable
          limit={5}
        />
      ))}
      {!!sections.length && (
        <Action
          title={"Ask about " + detail}
          onPress={() => open("Ask", detail)}
        />
      )}
      {detail === "Finance" && gateway.has("start_credit_report_import") && (
        <Card>
          <Label kind="heading">Credit report</Label>
          <Label>
            Choose a text-based credit report PDF in the browser. Review the
            extracted text before saving. You can leave without saving. The
            upload link expires after 15 minutes.
          </Label>
          <Handoff
            gateway={gateway}
            kind="report"
            title="Import a credit report"
          />
        </Card>
      )}
    </>
  );
}
