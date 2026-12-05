# Individual authentication and trusted identity propagation

- Status: Accepted for token validation (done in the gateway); trusted propagation to a separate Lens is deferred until the first split, see [ADR-0016](0016-in-house-gateway-hosting-lenses-in-process.md)
- Date: 2026-12-04

## Context

The same household node may serve multiple people. A shared API token identifies an application, not the human asking a question, and cannot safely resolve "my records" or enforce adult-to-adult privacy. Identity headers supplied by an untrusted client can be forged.

## Decision

Use individual user authentication through an OAuth 2.1 / OpenID Connect-compatible identity provider and authorization flow supported by the chosen MCP client. Bind the authenticated issuer and subject pair to a local GuardianEye User and Person record. Never use email address alone as the durable identity key; preserve the issuer-qualified subject.

The Gateway validates the access token's signature, issuer, audience, expiry, and required scopes. It forwards identity to the household node only over a trusted authenticated channel, using a short-lived, audience-restricted assertion or equivalent cryptographically protected context. The node validates that context and independently evaluates household membership, subject grants, domain scope, and operation permissions.

Do not accept caller identity from arbitrary MCP arguments, query parameters, or plain HTTP headers. Do not log access tokens or secrets. Support revocation and session expiration.

## Consequences

- Each adult has an individual identity and can be authorized separately.
- Provider connection ownership is distinct from the patient/data subject represented by the connection.
- "My records" resolves from the authenticated identity-to-Person mapping.
- AI client compatibility is a deployment gate: if a client cannot authenticate safely, it cannot receive access to private household data through an insecure fallback.
