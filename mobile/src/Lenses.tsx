import { Handoff } from "./Handoff";
import React from "react";
import { available } from "./lensViews";
import { Results } from "./Results";
import { Action, Card, Label } from "./ui";
import type { Screen } from "./Workspace";

export function Lenses({ gateway, detail, open }: Screen) {
  const options = available(gateway);
  if (!options.length)
    return (
      <Label>
        No supported Lenses are available. Check your gateway access.
      </Label>
    );
  if (!detail)
    return (
      <>
        {[...new Set(options.map((v) => v.lens))].map((lens) => (
          <Card key={lens}>
            <Label kind="heading">{lens}</Label>
            {options
              .filter((v) => v.lens === lens)
              .map((v) => (
                <Label key={v.tool}>{v.title}</Label>
              ))}
            <Action
              title={"Open " + lens}
              onPress={() => open("Lenses", lens)}
            />
          </Card>
        ))}
      </>
    );
  return (
    <>
      <Label kind="heading">{detail}</Label>
      <Action
        title={"Ask about " + detail}
        onPress={() => open("Ask", detail)}
      />
      {detail === "Finance" && gateway.has("start_credit_report_import") && (
        <Card>
          <Label kind="heading">Capture a credit report</Label>
          <Label>
            Select a text-based credit report PDF in the browser. Review the
            extracted text, then confirm or discard it. The link expires after
            15 minutes.
          </Label>
          <Handoff
            gateway={gateway}
            kind="report"
            title="Import a credit report"
          />
        </Card>
      )}
      {options
        .filter((v) => v.lens === detail)
        .map((view) => (
          <Results
            key={view.tool}
            gateway={gateway}
            {...view}
            filterable
            limit={5}
          />
        ))}
    </>
  );
}
