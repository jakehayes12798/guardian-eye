import { Platform } from "react-native";
import Auth0 from "react-native-auth0";
import Constants from "expo-constants";
import { fetch } from "expo/fetch";
import { Gateway } from "./gateway";
import { session } from "./session";

type Config = {
  domain: string;
  clientId: string;
  audience: string;
  origin: string;
  customScheme: string;
};
function isConfig(value: unknown): value is Config {
  if (!value || typeof value !== "object") return false;
  const config = value as Partial<Config>;
  return [
    config.domain,
    config.clientId,
    config.audience,
    config.origin,
    config.customScheme,
  ].every((field) => typeof field === "string" && field.trim().length > 0);
}

function createClient(config: Config) {
  const auth = new Auth0({ domain: config.domain, clientId: config.clientId });
  const account = session(
    auth.credentialsManager,
    auth.webAuth,
    config.audience,
    config.customScheme,
    (diagnostic) => console.warn("GuardianEye Auth0 diagnostic", diagnostic),
  );
  return {
    ...account,
    gateway: (expired: (reason: string) => void) =>
      new Gateway(
        config.origin,
        account.token,
        (url, options) =>
          fetch(url, {
            ...options,
            headers: {
              ...options.headers,
              "GuardianEye-Platform": Platform.OS,
            },
          }),
        expired,
      ),
  };
}
// Expo's public manifest can represent the unset gateway entry as an empty object.
const config: unknown = Constants.expoConfig?.extra?.gateway;
export const client = isConfig(config) ? createClient(config) : null;
