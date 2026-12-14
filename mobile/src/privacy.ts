import { safeErrorCode } from "./session.ts";

type Protection = {
  capture: () => Promise<void>;
  switcher?: () => Promise<void>;
};
export async function enforcePrivacy(
  protect: Protection,
  report: (stage: string, code: string) => void = (stage, code) =>
    console.warn("GuardianEye privacy diagnostics", { stage, code }),
): Promise<"ready" | "blocked"> {
  for (const stage of ["capture", "switcher"] as const) {
    try {
      if (stage === "switcher" && !protect.switcher) continue;
      await protect[stage]!();
    } catch (error) {
      report(stage, safeErrorCode(error));
      return "blocked";
    }
  }
  return "ready";
}
