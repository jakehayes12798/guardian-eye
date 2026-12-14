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
const config = Constants.expoConfig?.extra?.gateway as Config | undefined;
export const client = config ? createClient(config) : null;
