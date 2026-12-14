import {
  enableAppSwitcherProtectionAsync,
  preventScreenCaptureAsync,
} from "expo-screen-capture";

export async function protect() {
  await preventScreenCaptureAsync();
  await enableAppSwitcherProtectionAsync(1);
}
