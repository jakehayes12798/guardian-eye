import { requireOptionalNativeModule } from "expo";

type NativePreferences = {
  getHomePin(member: string, household: boolean): Promise<string | null>;
  setHomePin(member: string, household: boolean, tool: string): Promise<void>;
};

const native = requireOptionalNativeModule<NativePreferences>(
  "GuardianEyeCapabilities",
);

export async function loadPin(member: string, household: boolean) {
  return (await native?.getHomePin?.(member, household)) ?? "";
}

export async function storePin(
  member: string,
  household: boolean,
  tool: string,
) {
  if (!native?.setHomePin)
    throw new Error(
      "This build does not include Home preferences. Install the current GuardianEye app to save pins.",
    );
  await native.setHomePin(member, household, tool);
}
