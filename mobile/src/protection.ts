import { preventScreenCaptureAsync } from "expo-screen-capture";
// Protection remains enabled for the application lifetime.
export const protect = { capture: preventScreenCaptureAsync };
