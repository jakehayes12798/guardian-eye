import { GatewayError, SessionError } from "./gateway.ts";
import type { CredentialsManager, WebAuthProvider } from "react-native-auth0";

export function session(
  manager: CredentialsManager,
  browser: WebAuthProvider,
  audience: string,
  customScheme: string,
) {
  // Serialize renewals so logout always runs after the last secure-store update.
  let renewal: Promise<string> | undefined;
  let signedOut = false;
  async function clear() {
    signedOut = true;
    await renewal?.catch(() => {});
    try {
      await manager.clearCredentials();
    } catch {
      throw new GatewayError(
        "Secure storage could not clear the session. Clear the app’s storage before sharing this phone.",
      );
    }
  }
  return {
    async login() {
      await clear();
      try {
        const credentials = await browser.authorize(
          {
            audience,
            scope: "openid offline_access guardianeye:read guardianeye:write",
            additionalParameters: { prompt: "login" },
          },
          { customScheme },
        );
        await manager.saveCredentials(credentials);
        signedOut = false;
      } catch {
        throw new GatewayError(
          "Sign-in was cancelled or Auth0 could not complete it. Check your connection and try again.",
        );
      }
    },
    async token() {
      if (signedOut) throw new SessionError();
      renewal ??= manager
        .getCredentials(undefined, 60)
        .then((credentials) => credentials.accessToken)
        .catch(() => {
          throw new SessionError();
        })
        .finally(() => {
          renewal = undefined;
        });
      return renewal;
    },
    clear,
    async logout() {
      await clear();
      try {
        await browser.clearSession({}, { customScheme });
      } catch {
        throw new GatewayError(
          "Local data cleared. Browser sign-out did not finish. Close the Auth0 browser session before switching accounts.",
        );
      }
    },
  };
}
