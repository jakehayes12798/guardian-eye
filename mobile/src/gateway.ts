export class GatewayError extends Error {}
export class AccessError extends GatewayError {}
export class RequestOutcomeUnknown extends GatewayError {}
export class SessionError extends GatewayError {
  constructor(reference?: string | null) {
    super(
      reference && /^[a-f0-9]{32}$/.test(reference)
        ? "Native session rejected. Sign in again. If this repeats, ask the operator to check the signed session claim and linked login using reference " +
            reference +
            "."
        : "Your session expired or was rejected. Sign in again with your household account.",
    );
  }
}
export function message(error: unknown) {
  return error instanceof GatewayError
    ? error.message
    : "GuardianEye could not finish the request. Check your network and reconnect.";
}

export function object(value: unknown): Record<string, unknown> {
  if (!value || typeof value !== "object" || Array.isArray(value))
    throw malformed();
  return value as Record<string, unknown>;
}
export function rows(value: unknown) {
  if (!Array.isArray(value)) throw malformed();
  return value.map(object);
}
function malformed() {
  return new GatewayError(
    "The gateway sent an unexpected response. Check the gateway version and reconnect.",
  );
}
function json(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    throw malformed();
  }
}

// Stateless Streamable HTTP can reply with JSON or a finite SSE stream.
export function responseResult(
  text: string,
  type: string,
  id: number,
): unknown {
  const events = type.startsWith("text/event-stream")
    ? text
        .split(/\r?\n\r?\n/)
        .map((event) =>
          event
            .split(/\r?\n/)
            .filter((l) => l.startsWith("data:"))
            .map((l) => l.slice(5).trimStart())
            .join("\n"),
        )
        .filter(Boolean)
    : type.startsWith("application/json")
      ? [text]
      : [];
  for (const data of events) {
    const envelope = object(json(data));
    if (envelope.id !== id || envelope.jsonrpc !== "2.0") continue;
    if (envelope.error)
      throw new GatewayError(
        "The gateway rejected the MCP request. Refresh access and check the server version.",
      );
    if ("result" in envelope) return envelope.result;
  }
  throw malformed();
}

type Send = (
  url: string,
  options: {
    method: "POST";
    redirect: "error";
    signal: AbortSignal;
    headers: Record<string, string>;
    body: string;
    credentials: "omit";
  },
) => Promise<Pick<Response, "ok" | "status" | "headers" | "text">>;
export type Arguments = Record<string, string | number | boolean>;
const version = "2025-11-25";

export class Gateway {
  readonly origin: string;
  private readonly token: () => Promise<string>;
  private readonly send: Send;
  private readonly invalidate: (reason: string) => void;
  private readonly pending = new Set<AbortController>();
  private sequence = 0;
  private closed = false;
  private tools = new Set<string>();

  constructor(
    origin: string,
    token: () => Promise<string>,
    send: Send,
    invalidate: (reason: string) => void,
  ) {
    this.origin = origin;
    this.token = token;
    this.send = send;
    this.invalidate = invalidate;
  }
  close() {
    this.closed = true;
    this.tools.clear();
    for (const request of this.pending) request.abort();
  }
  has(name: string) {
    return !this.closed && this.tools.has(name);
  }

  private async post(
    method: string,
    params: object,
    notification = false,
  ): Promise<unknown> {
    if (this.closed) throw new SessionError();
    const id = notification ? undefined : ++this.sequence;
    const controller = new AbortController();
    this.pending.add(controller);
    const timeout = setTimeout(() => controller.abort(), 15000);
    try {
      const access = await this.token();
      if (!access || this.closed) throw new SessionError();
      const response = await this.send(this.origin + "/mcp", {
        method: "POST",
        credentials: "omit",
        redirect: "error",
        signal: controller.signal,
        headers: {
          Authorization: "Bearer " + access,
          "Content-Type": "application/json",
          Accept: "application/json, text/event-stream",
          "Cache-Control": "no-store",
          "MCP-Protocol-Version": version,
        },
        body: JSON.stringify({ jsonrpc: "2.0", id, method, params }),
      });
      if (this.closed) throw new SessionError();
      if (response.status === 401)
        throw new SessionError(
          response.headers.get("GuardianEye-Session-Reference"),
        );
      if (response.status === 403)
        throw new AccessError(
          "Gateway access denied. Check the account allow-list and API permissions with your administrator.",
        );
      if (response.status === 429)
        throw new GatewayError(
          "The gateway request limit was reached. Wait a minute before retrying.",
        );
      if (!response.ok)
        throw new GatewayError(
          "Gateway HTTP " +
            response.status +
            ". Check gateway availability before retrying.",
        );
      if (id === undefined) return;
      const text = await response.text();
      if (this.closed) throw new SessionError();
      return responseResult(
        text,
        response.headers.get("content-type") ?? "",
        id,
      );
    } catch (error) {
      if (error instanceof SessionError && !this.closed) {
        this.close();
        this.invalidate(error.message);
      }
      if (error instanceof GatewayError) throw error;
      throw new RequestOutcomeUnknown(
        controller.signal.aborted
          ? "The gateway request timed out or was cancelled. Refresh to check the outcome before retrying."
          : "The gateway could not be reached. Check the network and configured HTTPS address.",
      );
    } finally {
      clearTimeout(timeout);
      this.pending.delete(controller);
    }
  }

  async connect() {
    const hello = object(
      await this.post("initialize", {
        protocolVersion: version,
        capabilities: {},
        clientInfo: { name: "GuardianEye mobile", version: "0.1.0" },
      }),
    );
    if (hello.protocolVersion !== version) throw malformed();
    await this.post("notifications/initialized", {}, true);
    const available = new Set<string>();
    let cursor: unknown;
    const cursors = new Set<string>();
    do {
      const page = object(await this.post("tools/list", { cursor }));
      for (const tool of rows(page.tools)) {
        if (typeof tool.name !== "string") throw malformed();
        available.add(tool.name);
      }
      cursor = page.nextCursor;
      if (cursor != null) {
        if (
          typeof cursor !== "string" ||
          cursors.has(cursor) ||
          cursors.size >= 20
        )
          throw malformed();
        cursors.add(cursor);
      }
    } while (cursor);
    this.tools = available;
  }

  async call(name: string, args: Arguments = {}): Promise<unknown> {
    if (!this.has(name))
      throw new AccessError(
        "This operation is unavailable for your account. Reconnect to refresh permissions.",
      );
    const result = object(
      await this.post("tools/call", { name, arguments: args }),
    );
    if (result.isError) {
      const messages = Array.isArray(result.content)
        ? result.content.map((block) =>
            typeof block?.text === "string" ? block.text : "",
          )
        : [];
      const reference = messages.find((text) =>
        /^GuardianEye reference [a-f0-9]{32}$/.test(text),
      );
      const reason = messages.some(
        (text) =>
          text === "invalid-date" ||
          text.endsWith("is not a valid yyyy-MM-dd date."),
      )
        ? "Invalid date. Enter a calendar date in yyyy-MM-dd format."
        : messages.some(
              (text) => text === "access" || text.startsWith("Not permitted:"),
            )
          ? "Access denied. Check your account permissions and reconnect."
          : messages.includes("input")
            ? "The gateway rejected an argument. Check required fields and formats."
            : "The tool failed. Check the outcome before retrying.";
      const Rejection = reason.startsWith("Access denied")
        ? AccessError
        : GatewayError;
      throw new Rejection(
        name.replaceAll("_", " ") +
          ". " +
          reason +
          (reference
            ? " Give the operator this " + reference + "."
            : " Ask the operator to inspect the gateway tool audit for this request time."),
      );
    }
    const block = rows(result.content).find((row) => row.type === "text");
    if (typeof block?.text !== "string") throw malformed();
    return json(block.text);
  }
}
