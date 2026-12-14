import { preventScreenCaptureAsync } from "expo-screen-capture";
// Protection remains enabled for the application lifetime.
export async function protect() {
  await preventScreenCaptureAsync();
}
