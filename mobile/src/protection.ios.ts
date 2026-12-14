import {
  enableAppSwitcherProtectionAsync,
  preventScreenCaptureAsync,
} from "expo-screen-capture";

export const protect = {
  capture: preventScreenCaptureAsync,
  switcher: () => enableAppSwitcherProtectionAsync(1),
};
