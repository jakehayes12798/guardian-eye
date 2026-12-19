import { GatewayError, SessionError } from "./gateway.ts";
import type {
  Credentials,
  CredentialsManager,
  WebAuthProvider,
} from "react-native-auth0";

export class SignInCancelled extends GatewayError {}

export type SessionDiagnostic = {
  stage: "authorize" | "secure_store";
  code: string;
};
type DiagnosticSink = (diagnostic: SessionDiagnostic) => void;

export function safeErrorCode(error: unknown): string {
  if (!error || typeof error !== "object" || !("code" in error))
    return "unclassified";
  const code = error.code;
  return typeof code === "string" && /^[A-Za-z0-9_.-]{1,64}$/.test(code)
    ? code
    : "unclassified";
}

export function session(
  manager: CredentialsManager,
  browser: WebAuthProvider,
  audience: string,
  customScheme: string,
  onDiagnostic: DiagnosticSink = () => {},
) {
  let renewal: Promise<Credentials> | undefined;
  let signedOut = false;
  function report(stage: SessionDiagnostic["stage"], error: unknown) {
    const diagnostic = { stage, code: safeErrorCode(error) };
    try {
      onDiagnostic(diagnostic);
    } catch {
      /* Diagnostics never break authentication. */
    }
    return diagnostic.code;
  }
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
      let credentials;
      try {
        credentials = await browser.authorize(
          {
            audience,
            scope: "openid offline_access guardianeye:read guardianeye:write",
            additionalParameters: { prompt: "login" },
          },
          { customScheme },
        );
      } catch (error) {
        const code = report("authorize", error);
        if (code === "a0.session.user_cancelled")
          throw new SignInCancelled(
            "Sign-in was cancelled. Retry when you are ready.",
          );
        throw new GatewayError(
          `Auth0 sign-in failed (${code}). Check the native callback URL, tenant domain, API audience and granted permissions; ask an administrator to inspect the device diagnostic.`,
        );
      }
      try {
        await manager.saveCredentials(credentials);
        signedOut = false;
      } catch (error) {
        const code = report("secure_store", error);
        throw new GatewayError(
          `Auth0 sign-in succeeded, but secure credential storage failed (${code}). Check device storage and lock-screen settings; do not hand off this device until its app credentials are cleared.`,
        );
      }
    },
    async credentials() {
      if (signedOut) throw new SessionError();
      renewal ??= manager
        .getCredentials(undefined, 60)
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
