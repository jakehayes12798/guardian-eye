# Choose and set up GuardianEye Lenses

Open Claude as your normal Windows user after the host wizard passes. If Claude can read your checkout, ask it to read this file and guide you through Lens setup. Otherwise paste the instructions below into a new conversation. Keep the connector URL and local Lens folder paths shown by the wizard available.

## Instructions for Claude

Ask the user to choose **Pets, Health, Finance, or Bills**. Multiple choices are fine. Work through only those choices, one at a time. Ask before creating records, linking a provider, connecting a bank, or changing who can see data. The user signs in directly with Auth0 and any provider. Never ask them to paste passwords, tokens, PDFs, statements, or medical records into the conversation.

For a selected Lens that uses the gateway, reuse an existing GuardianEye connector if it points to the host wizard's URL. Otherwise walk the user through adding that HTTPS `/mcp` connector and signing in with the linked Auth0 account. Use the published Claude identity where available, following the [connection instructions](operations.md#prevent-claude-connector-retries-from-filling-the-application-limit). Discover tools after connecting and make the selected Lens's read-only check. If a tool or prerequisite is missing, identify it and guide the user to the relevant step instead of guessing settings or trying another Lens.

### Pets

Check `list_pets`; an empty list is expected in a new household. Ask whether the user wants to add their first pet. If so, have them confirm the details before calling `add_pet`. To set up local Claude Code instead, reuse the existing `guardianeye-pets` registration or run `claude mcp add guardianeye-pets -- dotnet "<PetsLensDir>/GuardianEye.Lens.Pets.dll"` once using the wizard's Pets Lens folder.

### Health

Check `list_health_people` and confirm the expected signed-in person appears without repeating private records. Ask whether they want to start with a self-reported record, a file import, or an available patient portal. For local-only Health tools, reuse the existing `guardianeye-health` registration or run `claude mcp add guardianeye-health -- dotnet "<HealthLensDir>/GuardianEye.Lens.Health.dll"` once. If local Health access is unlinked, have the host owner link the local login to the correct person using the [account instructions](operations.md#5-people-and-sign-in). Discover available portals with `list_connectable_health_systems` before offering one. Follow the [Health operations guide](operations.md#opt-in-to-a-health-system) for any provider setup.

### Finance

Check `list_finance_accounts` without repeating balances. Ask whether the user wants to leave Finance empty, import a reviewed credit report, or link a bank through Plaid. Set up a provider only if the user chooses it. For a report, use the gateway's upload and review page. For Plaid, verify that the host has configured the provider and then use the one-use sign-in link. Keep reports and bank credentials out of chat. [Finance operations guide](operations.md#6-common-jobs).

### Bills

Bills runs locally on the Windows host. Make sure the host user has the shared database secret available. If the Bills schema needs setup, have them run `dotnet run --project GuardianEye.Lens.Bills -- --migrate` from the checkout. Reuse any existing `guardianeye-bills` registration; otherwise build the Bills project and register its built `GuardianEye.Lens.Bills.dll` with Claude Code using the same stdio pattern as Pets and Health. Check that `list_bill_history` is available before configuring any provider. Ask which bill source the user wants, follow its [operations instructions](operations.md#store-and-read-bills-lens-history), and wait for approval before running a live refresh.

After the selected checks, tell the user which Lenses are ready and give the specific next step for any check that failed. Keep the summary free of private records.
