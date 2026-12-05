# Sources are unrelated types, not implementations of a shared interface

- Status: Accepted

`IBillSource`, `IFinanceSource`, and future `I{Domain}Source` types share a naming
convention, which strongly implies they should share a parent interface — but they
don't, deliberately. `IBillSource` is shaped around Playwright browser automation
(`Task LoginAsync(IPage page)`, inherited from today's `IGuardianEye`); `IFinanceSource`
is shaped around Plaid's REST API and token exchange, with no browser involved at all.
There's no method signature or return type that's honestly meaningful across both —
a shared interface would be a same-named badge, not a real abstraction, and would
fight future domains whose mechanics differ again (a Health Lens parsing an export
file, say).

What's actually shared across domains is `GuardianEye.Core` (credential resolution,
logging, config) and the naming/registration convention, not a type hierarchy. If a
genuine cross-domain need ever emerges (e.g. a shared retry/timeout wrapper), it
belongs on composition (a decorator or helper in Core), not forced into the Source
interfaces themselves.
