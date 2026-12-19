import { test } from "node:test";
import assert from "node:assert/strict";
import {
  Gateway,
  SessionError,
  responseResult,
} from "../../mobile/src/gateway.ts";
import { session } from "../../mobile/src/session.ts";

function fixture(status = 200) {
  let expired = 0;
  const calls = [];
  let resolveCall;
  const send = async (url, options) => {
    assert.equal(url, "https://gateway.example.test/mcp");
    assert.equal(options.headers.Authorization, "Bearer synthetic");
    assert.equal(options.redirect, "error");
    const { id, method, params } = JSON.parse(options.body);
    calls.push(method);
    let result;
    if (method === "initialize")
      result = { protocolVersion: params.protocolVersion };
    if (method === "notifications/initialized")
      return new Response(null, { status: 202 });
    if (method === "tools/list")
      result = params.cursor
        ? { tools: [{ name: "two" }] }
        : { tools: [{ name: "one" }], nextCursor: "next" };
    if (method === "tools/call") {
      if (status === "delayed")
        await new Promise((resolve) => {
          resolveCall = resolve;
        });
      else if (typeof status === "object")
        return Response.json({ jsonrpc: "2.0", id, result: status });
      else if (status !== 200)
        return new Response("private details", { status });
      result = { content: [{ type: "text", text: '{"example":true}' }] };
    }
    return Response.json({ jsonrpc: "2.0", id, result });
  };
  const gateway = new Gateway(
    "https://gateway.example.test",
    async () => "synthetic",
    send,
    () => expired++,
  );
  return {
    gateway,
    calls,
    expired: () => expired,
    finish: () => resolveCall(),
  };
}
test("tool failures distinguish validation and access and never echo private details", async () => {
  for (const [text, pattern] of [
    ["'private' is not a valid yyyy-MM-dd date.", /yyyy-MM-dd/],
    ["Not permitted: private", /permissions/],
    ["private", /operator.*0123456789abcdef0123456789abcdef/],
  ]) {
    const { gateway } = fixture({
      isError: true,
      content: [
        { type: "text", text },
        {
          type: "text",
          text: "GuardianEye reference 0123456789abcdef0123456789abcdef",
        },
      ],
    });
    await gateway.connect();
    await assert.rejects(
      gateway.call("one"),
      (e) => pattern.test(e.message) && !e.message.includes("private"),
    );
  }
});
test("authenticated discovery pages, unavailable tools and structured results", async () => {
  const { gateway, calls } = fixture();
  await gateway.connect();
  assert.deepEqual(calls, [
    "initialize",
    "notifications/initialized",
    "tools/list",
    "tools/list",
  ]);
  assert.equal(gateway.has("two"), true);
  await assert.rejects(gateway.call("unavailable"), /refresh permissions/);
  assert.deepEqual(await gateway.call("one"), { example: true });
  assert.equal(calls.length, 5);
});
test("SSE ignores unrelated notifications, rejects mismatched ids and hides malformed content", () => {
  assert.equal(
    responseResult(
      'data: {"method":"progress"}\r\n\r\ndata: {"id":1,"jsonrpc":"2.0","result":42}\n\n',
      "text/event-stream",
      1,
    ),
    42,
  );
  for (const text of ["private", '{"jsonrpc":"2.0","id":2,"result":1}'])
    assert.throws(
      () => responseResult(text, "application/json", 1),
      /gateway version/,
    );
});
for (const [status, error] of [
  [401, /Sign in/],
  [403, /allow-list/],
  [429, /Wait/],
  [503, /503/],
]) {
  test("HTTP " + status + " never echoes body or retries writes", async () => {
    const { gateway, calls, expired } = fixture(status);
    await gateway.connect();
    await assert.rejects(
      gateway.call("one"),
      (e) => error.test(e.message) && !e.message.includes("private"),
    );
    assert.equal(expired(), status === 401 ? 1 : 0);
    assert.equal(calls.filter((c) => c === "tools/call").length, 1);
  });
}
test("only opaque native session references reach the sign-in screen", () => {
  const ref = "0123456789abcdef0123456789abcdef";
  assert.match(
    new SessionError(ref).message,
    /operator.*linked login.*01234567/,
  );
  assert.doesNotMatch(new SessionError("private").message, /private/);
});
test("late responses cannot escape a closed session", async () => {
  const { gateway, finish } = fixture("delayed");
  await gateway.connect();
  const result = gateway.call("one");
  await new Promise((resolve) => setImmediate(resolve));
  gateway.close();
  finish();
  await assert.rejects(result, SessionError);
  assert.equal(gateway.has("one"), false);
});
test("renewal uses secure storage and logout clears it even when browser logout fails", async () => {
  const events = [];
  const account = session(
    {
      async saveCredentials() {
        events.push("save");
      },
      async clearCredentials() {
        events.push("clear");
      },
      async getCredentials(_, ttl) {
        events.push(ttl);
        return { accessToken: "example" };
      },
    },
    {
      async authorize(options) {
        assert.equal(options.additionalParameters.prompt, "login");
        return {};
      },
      async clearSession() {
        events.push("browser");
        throw Error("private");
      },
    },
    "api",
    "app.auth0",
  );
  await account.login();
  await Promise.all([account.credentials(), account.credentials()]);
  await assert.rejects(account.logout(), /Browser sign-out/);
  await assert.rejects(account.credentials(), SessionError);
  assert.deepEqual(events, ["clear", "save", 60, "clear", "browser"]);
});
test("invalid refresh never sends a rejected credential to the gateway", async () => {
  const account = session(
    {
      async getCredentials() {
        throw Error("private");
      },
    },
    {},
    "api",
    "app.auth0",
  );
  let expired = false;
  const gateway = new Gateway(
    "https://gateway.example.test",
    async () => (await account.credentials()).accessToken,
    () => assert.fail(),
    () => (expired = true),
  );
  await assert.rejects(gateway.connect(), SessionError);
  assert.equal(expired, true);
});

import { shouldReconnectOnResume } from "../../mobile/src/lifecycle.ts";

test("foreground resume reconnects an existing session but not a fresh launch", () => {
  assert.equal(shouldReconnectOnResume("background", "active", true), true);
  assert.equal(shouldReconnectOnResume("inactive", "active", true), true);
  assert.equal(shouldReconnectOnResume("active", "active", true), false);
  assert.equal(shouldReconnectOnResume("background", "active", false), false);
  assert.equal(shouldReconnectOnResume("active", "background", true), false);
});

test("Auth0 failures retain only safe stage and error-code diagnostics", async () => {
  const diagnostics = [];
  const account = session(
    {
      async clearCredentials() {},
      async saveCredentials() {
        throw Object.assign(Error("private secret"), {
          code: "secure_store_unavailable",
        });
      },
    },
    {
      async authorize() {
        return {};
      },
    },
    "api",
    "app.auth0",
    (entry) => diagnostics.push(entry),
  );
  await assert.rejects(
    account.login(),
    /secure credential storage failed \(secure_store_unavailable\)/,
  );
  assert.deepEqual(diagnostics, [
    { stage: "secure_store", code: "secure_store_unavailable" },
  ]);
  assert.ok(!JSON.stringify(diagnostics).includes("private"));
});

test("Auth0 authorization failures expose actionable setup guidance without raw errors", async () => {
  const diagnostics = [];
  const account = session(
    { async clearCredentials() {} },
    {
      async authorize() {
        throw Object.assign(Error("private token"), {
          code: "invalid_request",
        });
      },
    },
    "api",
    "app.auth0",
    (entry) => diagnostics.push(entry),
  );
  await assert.rejects(
    account.login(),
    /native callback URL, tenant domain, API audience/,
  );
  assert.deepEqual(diagnostics, [
    { stage: "authorize", code: "invalid_request" },
  ]);
  assert.ok(!JSON.stringify(diagnostics).includes("private"));
});
