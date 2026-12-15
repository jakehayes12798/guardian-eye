# Contributing

GuardianEye is a personal project made public. Issues and pull requests are welcome, but it is built for one household
and the maintainer decides what fits.

## Before you start

- Read [CONTEXT.md](CONTEXT.md) (terms) and the [ADRs](docs/adr/README.md) (decisions and their status). A change that
  contradicts an accepted ADR needs a new ADR that supersedes it, not a quiet rewrite.
- For anything beyond a small fix, open an issue first so the approach can be agreed.
- To suggest an integration, search existing [Discussions](https://github.com/jakehayes12798/guardian-eye/discussions) and [Issues](https://github.com/jakehayes12798/guardian-eye/issues) using the service name and alternate names. Reply to an existing request when it matches; otherwise start a discussion in [Integrations](https://github.com/jakehayes12798/guardian-eye/discussions/categories/integrations). Share the goal and known official API or export options, and keep credentials and personal, health, or financial data out of public discussions. Discussions are exploratory; accepted ideas are scoped and tracked as Issues.
- Report security problems privately; see [SECURITY.md](SECURITY.md).

## Keep private data out

This repository is public. Never commit secrets, connection strings, tokens, real health or financial records, or logs from
a real system. Test fixtures must be synthetic. Secrets belong in Bitwarden Secrets Manager or .NET User Secrets.

## Build and test

Requires the .NET 11 SDK and, for the database tests, a PostgreSQL 17 server.

```powershell
dotnet build GuardianEye.slnx
```

The database tests run against a scratch database named by the `GUARDIANEYE_TEST_DB` environment variable (a normal
connection string). `scripts\create-test-database.ps1 -Run` creates one and runs the tests; without the variable, those
tests are skipped. The database name must contain `test`; the tests refuse to start against any other database, because
they create synthetic people and providers that cannot be cleaned out of a real data store. CI runs the same tests against
a PostgreSQL service on every pull request.

## Runtime async

Every project compiles with runtime-native async (`runtime-async=on`, .NET 11), set once in `Directory.Build.props`. A debugger,
profiler or stack dump then shows an async method's own frames instead of compiler-generated state-machine frames; exception
stack traces are the same either way. A new project gets it without any setting. If a project has to opt out, set
`<UseRuntimeAsync>false</UseRuntimeAsync>` in its project file and say why in the pull request. A project that sets its own
`Features` must append to it (`$(Features);...`) rather than replace it. `RuntimeAsyncTests` fails when a shipped assembly
contains no runtime-async method.

## Tool errors

The MCP library hides the message of every exception except `McpException`, so a remote assistant sees only "An error occurred
invoking" unless a tool converts its failures. Run every `[McpServerTool]` body through `ToolErrors.RunAsync("tool_name", ...)`
(`GuardianEye.Core.Tools`). It keeps the message of a `ToolException`, an `ArgumentException`, an `UnauthorizedAccessException` or
an exception that implements `ICallerFacingException`, and reports anything else with its type and a log reference. Throw
`ToolException` for a failure the caller can act on, with what failed, the specific cause and the next step, and no secret or personal
data. A test fails when a Pets, Finance, Bills or Media tool skips the wrapper.

## Formatting

Restore the pinned CSharpier tool, then format before opening a pull request:

```powershell
dotnet tool restore
dotnet csharpier format .
```

CI runs `dotnet csharpier check .` and fails if any supported file needs formatting.

## Pull requests

- Branch from `main`; keep a PR to one logical change.
- Add or update tests with the change. Database behavior needs a test against real PostgreSQL.
- Do not edit [CHANGELOG.md](CHANGELOG.md). Releases are automated and the notes are generated from PR titles, so write the title as the line you want in the release notes.
- Update the docs that describe what you changed (`docs/operations.md`, the ADR index, the README).
- Pin every GitHub Action in `.github/workflows` to a full commit SHA with the version in a trailing comment (`uses: actions/checkout@<sha> # v7.0.1`). The repository requires it, and Dependabot keeps the SHAs current.
- Line endings are LF everywhere (`.editorconfig` and `.gitattributes` enforce it).
- PRs are squash merged, so write the title as the commit message you want to keep.

Issues are tracked on the GitHub Project "GuardianEye roadmap".
