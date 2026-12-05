# Household safety, network awareness, location, and personal integrations

**Status:** Proposed — household preferences incorporated  
**Scope:** Household-wide safety and situational awareness across network activity, location history, calendars, and email  
**Related architecture:** `CONTEXT.md`, [home-node deployment](home-node-deployment.md), [household media library](household-media-library-and-sharing.md), ADR-0007 (identity and authorization), ADR-0009 (ingestion provenance and sync history), ADR-0012 (identity propagation), ADR-0013 (availability and recovery), ADR-0016 (Gateway hosting)

## 1. Vision

Explore GuardianEye as a household safety and awareness system: a trusted assistant that can answer useful questions across the household's own data sources, identify genuinely concerning signals, and help the family respond thoughtfully.

Examples:

- "GuardianEye, is anything unusual happening on our home network?"
- "Are there safety concerns I should follow up on with my child?"
- "Where was my phone yesterday afternoon?" (for a device whose owner has enabled location sharing)
- "When did we last visit the pediatrician?"
- "Find the school email about tomorrow's schedule."
- "Is there a calendar conflict for the family this weekend?"

The system should be protective without becoming indiscriminate surveillance. Data access must be transparent, proportionate, purpose-limited, and individually authorized. Children should receive age-appropriate explanations of what is collected, what is private, and what circumstances can trigger a safety review. A parent/guardian role is not a blanket technical permission to read every person's messages, searches, or location history.

This is a proposal for exploration, not an implementation commitment. The household decisions recorded for this revision are: (1) the household router is a **TP-Link Archer AX1450**; its exact hardware revision, firmware, and operating mode still need to be confirmed; (2) location sharing should support a **family-sharing model**, with household members sharing with the family under explicit, visible, age-appropriate grants; and (3) child safety should use a **more protective, transparently supervised** approach on child-managed devices. These are product-direction decisions, not permission to silently collect every person's data.

## 2. Network awareness: what a router can and cannot see

A router can provide useful network-level signals, but it generally cannot reveal exact search terms or the full contents of HTTPS pages.

### DNS-level visibility

A household-controlled DNS resolver such as AdGuard Home or a router-integrated resolver can record domain lookups, timestamps, client/device identifiers (if DHCP and reverse DNS are configured), and whether a domain was blocked.

This can answer questions such as:

- Which device contacted a particular domain?
- Was a device repeatedly attempting to reach a known malicious or age-inappropriate domain?
- Did a device begin contacting a newly observed domain at an unusual time?
- Are DNS filtering rules being bypassed or failing?

It usually cannot answer:

- What exact phrase was typed into Google, Bing, YouTube, or another search engine?
- Which specific page or video was viewed on a shared HTTPS domain?
- What was written in a private message or submitted in a web form?

HTTPS encrypts page paths, query strings, and content from ordinary network observers. DNS logs normally reveal the hostname, not the search query. DNS-over-HTTPS (DoH), DNS-over-TLS (DoT), VPNs, cellular data, and device-specific encrypted DNS can also reduce or bypass router visibility. Network enforcement can improve coverage but cannot guarantee complete observation.

### Candidate network components

**Known router — TP-Link Archer AX1450.** Use this as the initial network integration target, while keeping the adapter vendor-neutral so the architecture can support replacement hardware later. TP-Link's published AX1450 specifications list router and access-point operating modes, parental controls (including URL filtering and time controls), DHCP client listing and address reservation, guest networks, and a SPI firewall. The product documentation also describes device profiles for parental-control policies. These capabilities are useful for device inventory and basic household safeguards, but they do **not** establish that the router offers a supported API or exportable, timestamped DNS/query event stream suitable for GuardianEye alert ingestion.

Before implementation, record the exact hardware version (the TP-Link support page lists multiple AX1450 revisions), installed firmware build, and current operating mode. Confirm which features are exposed in the actual local admin UI and whether the router is the network gateway or only an access point. In access-point mode, some gateway features—including parental controls—may be unavailable. Do not change operating mode or firmware as part of discovery without the household owner's explicit approval.

Initial capability checklist:

- Router mode vs. access-point mode and whether another upstream gateway exists.
- Hardware revision and firmware build.
- DHCP client list and address reservation behavior.
- Parental-control profile and device assignment behavior.
- URL/content filtering and time-control capabilities.
- Guest-network isolation and device visibility.
- DNS configuration, whether custom DNS is honored by clients, and whether DNS-over-HTTPS/TLS or VPN use can be identified or controlled.
- Supported management API, event log, syslog, or export options (if any); do not assume undocumented endpoints are stable.

Evaluate, rather than commit immediately to:

- **AdGuard Home** or **Pi-hole** for household DNS filtering and query logs.
- **OpenWrt** or a capable router/firewall for per-device network identity, DHCP reservations, DNS enforcement, and network segmentation.
- A managed DNS service only if its privacy, retention, export/API, and data-location terms are acceptable.

AdGuard Home on the home node is a possible low-cost prototype, but the router should remain the network enforcement point where practical. If the home PC is offline, DNS must not fail in a way that takes down the household internet. Plan a reliable resolver fallback or run DNS on suitable always-on network hardware.

Assign stable device identities through DHCP reservations or another reliable inventory. A device name is not a human identity: shared tablets, borrowed phones, guest devices, MAC randomization, and device handoffs make attribution uncertain. GuardianEye must represent attribution confidence and never state that a person performed an action solely because a device made a request.

## 3. Search and browsing safety: privacy-preserving escalation

The selected direction is **more protective, transparently supervised monitoring for child-managed devices**, with **exception-based alerts rather than routine activity reporting**. The system should not report ordinary, harmless behavior (for example, using an AI assistant for homework) simply because it occurred. It should alert only when a defined safety signal crosses a documented threshold, and explain why the signal matters. This permits stronger safeguards than domain-only household monitoring, but not covert surveillance or indiscriminate collection. Explain the rules to children in age-appropriate language, identify which managed devices/profiles are covered, and provide a visible way to understand the monitoring status. Keep adult and guest devices outside child-monitoring policies unless their owners separately opt in.

The desired experience is not "record everything and let AI read it all." Prefer a layered model:

1. **Baseline network protection:** block known malware, phishing, and explicitly selected age-inappropriate categories using DNS/firewall policies.
2. **Low-detail telemetry:** retain limited domain-level events and device-level security signals, not full browsing histories by default.
3. **Risk-based alerts:** detect repeated blocked threats, suspicious domains, malware indicators, or other narrowly defined safety events.
4. **Supervised child-device signals:** for child-managed devices, evaluate transparent parental-control or managed-browser/device integrations that can provide more useful safety context than router DNS alone. Prefer on-device classification and narrow event summaries; disclose what categories/signals are collected, keep collection scoped to the supervised child profile, and avoid unrelated page contents, private conversations, credentials, and keystrokes. Exact search-query collection is not automatically required just because a protective posture was selected; justify it separately, minimize it, and make its limits and retention explicit.
5. **Human review:** an alert should explain its evidence and uncertainty. AI may summarize and prioritize; it should not autonomously punish, confront, or label a child.

Router DNS logs alone cannot support exact search-text monitoring. Search terms may be available only through a provider's account activity export/API, a supervised browser/device feature, or a purpose-built endpoint integration, each with separate consent, technical limitations, and privacy implications. Do not attempt TLS interception, install covert monitoring certificates, keyloggers, spyware, or hidden browser instrumentation.

### Alert policy: alert on meaningful risk, not ordinary life

The default notification model is **quiet unless there is a meaningful safety concern**. Do not generate alerts for ordinary learning, entertainment, curiosity, homework assistance, harmless searches, or routine website visits. In particular, do not treat use of generative AI for homework as a safety event.

Create a small, explicit set of alert classes, such as:

- **Critical:** credible indicators of imminent physical danger, exploitation/grooming, or an active account/device compromise. Notify promptly with evidence and confidence, and provide a clear human follow-up path.
- **High:** repeated, corroborated attempts to reach known malicious, exploitative, or explicitly blocked dangerous destinations; repeated security-control evasion; or a pattern of concerning signals that warrants human review.
- **Informational/security digest:** malware/phishing blocks and device security anomalies that are useful to know but do not require an interruptive alert, unless severity or repetition raises the risk.

Do not alert on a single ambiguous domain, a generic keyword, an ordinary AI/chatbot visit, or a single age-inappropriate category match without context. Require corroboration, repetition, or a high-confidence threat indicator for non-urgent alerts.

Avoid treating ordinary curiosity, a single ambiguous search, slang, health questions, or visits to support resources as proof of wrongdoing. Search language is context-dependent. False positives can be harmful, especially when they expose a child's sensitive questions or discourage them from seeking help.

Each alert should include:

- What signal triggered it and which source supplied it.
- Which device/profile is associated, and confidence in that association.
- Time window, rule/model version, and a concise explanation.
- What is unknown and plausible benign explanations.
- A recommended proportionate next step, not a verdict.
- Why this crossed the alert threshold and why ordinary activity would not.
- A retention/expiry policy and an audit record of who viewed it.

Support configurable severity thresholds and quiet hours for non-critical alerts. Critical alerts should not be silently suppressed by a digest schedule. Group repeated related events into one incident rather than flooding a parent with notifications. Let the parent review evidence and mark an alert as benign, which should tune future noise reduction without silently weakening protection.

Do not retain raw search text indefinitely. If query-level monitoring is ever approved, prefer on-device classification and transmit only a minimal alert summary where feasible. Provide age-appropriate notice and a way to review the household's monitoring rules.

## 4. Location history and location sharing

Historical location is useful for family logistics, remembering trips, finding a lost device, and answering questions about a person's own movements. It is also exceptionally sensitive.

### Selected model: family location sharing

The household wants a **family-sharing model**, rather than location being limited to one-off trip sharing or on-demand lookups. Design a family location group in which each eligible member's device can share with the family according to explicit, visible grants. Family sharing is the intended product experience; it is not a blanket technical authorization to track every person. Adults must individually opt in and choose the family members who can see their location. For children, use a transparent, age-appropriate guardian-managed policy on child-managed devices, explain the rules, and revisit them as the child matures. Do not silently enroll a device or infer consent from joining the household.

A dedicated GuardianEye mobile app (or a carefully selected existing location-sharing provider) could support this model. The app would request operating-system location permissions, explain background collection, and provide visible controls to pause sharing where appropriate, inspect history, export, and delete data. Support temporary pause and emergency/trip exceptions without making continuous collection invisible.

A location record should include:

- Person/device association and the source of the fix.
- Latitude/longitude, timestamp, and reported accuracy radius.
- Whether the fix was GPS, network-derived, or otherwise estimated, when available.
- Collection state and permission state.
- Retention expiry and any sharing grants.

Do not imply that a missing point means the person was somewhere else. Devices can be off, offline, out of battery, permission-restricted, or unable to obtain a fix. Display accuracy and gaps.

### Google Maps Timeline

Google Maps Timeline can provide a person's historical visits and routes when that person has enabled it. However, it is not safe to design around an assumed general-purpose public API that continuously streams every household member's Timeline into GuardianEye.

Google's current help documentation describes Timeline as device-centered and provides a user-initiated export path (for example, a `location-history.json` file on supported platforms). A first integration could therefore support a user explicitly exporting their own Timeline and importing the file into their own private GuardianEye location history, subject to format and policy validation. Re-check Google's current API and product documentation before implementation; do not scrape the Maps app or automate account access.

Google Maps Platform APIs are for mapping/geocoding/route presentation under their own terms; they are not a substitute for a person's consented location feed. Keep raw coordinates and imported Timeline data under the user's control and do not use Google Maps content in ways prohibited by its storage/caching terms.

### Location access rules

- Family sharing is the selected experience, but each adult must explicitly opt in and authorize the specific family viewers.
- Child-managed devices may follow a transparent, age-appropriate guardian-managed sharing policy with clear household rules and periodic review; do not hide tracking.
- A household membership record alone never grants access to another adult's location history.
- Provide pause, revoke, inspect, export, and delete controls.
- Support temporary sharing for a trip or emergency rather than requiring permanent sharing.
- Do not expose precise coordinates in general AI context unless needed for the request.
- Log access to another person's historical location and alert the data owner where appropriate.
- Define short, configurable retention periods and protect backups/deletion accordingly.

## 5. Google and personal productivity integrations

Calendar and Gmail integrations are practical and fit the existing Lens/Source model. Each Google account should be connected separately through OAuth, with each account owner explicitly authorizing the requested scopes.

### Calendar

Use the Google Calendar API for events, calendars, recurrence, and availability. Request read-only access by default; add write scopes only for features that create or edit events. Prefer narrow scopes such as `calendar.events.readonly` or `calendar.readonly` where they meet the use case, rather than broad calendar management.

Potential questions:

- "What's on the family calendar tomorrow?"
- "Find a time when everyone is free."
- "When is the next vet appointment?"
- "Do we have overlapping commitments?"

Calendar events can reveal health, school, religious, and relationship information. Apply per-calendar and per-event permissions; don't assume a shared household calendar makes all personal calendars visible.

### Gmail

Use the Gmail API through a dedicated integration with a separate OAuth grant per account. Start with read-only access and only the minimum message/metadata capabilities required. Search and summarize only mailboxes the caller is authorized to access.

Potential questions:

- "Find the email from the school about the field trip."
- "Did the vet send Whisper's lab results?"
- "Summarize the appointment instructions from my inbox."

Email bodies and attachments are highly sensitive. Avoid broad household-wide mailbox access. A user's mailbox should remain private unless they explicitly share a message, label, or mailbox scope. Store OAuth refresh tokens in the existing secret-management boundary, not in PostgreSQL plaintext or logs. Follow Google's current OAuth verification and restricted-scope requirements before distributing the integration.

### Integration pattern

Implement Google Calendar and Gmail as provider adapters behind their own domain Lens or integration boundary. Persist only what is necessary for indexing, synchronization, and user-approved workflows. Track source account, granted scopes, sync cursor/history, and revocation. Disconnecting an account must stop future sync and revoke/delete stored tokens; define what happens to previously imported data.

## 6. Cross-cutting identity and authorization

The same person may own multiple Google accounts and devices. A device may be shared. A parent may be authorized to manage a child's device settings but not automatically entitled to every sensitive record.

Every source connection and imported record must retain:

- Household ID.
- Owner/data subject.
- Source account or device identity.
- Authorized viewers and allowed operations.
- Consent/authorization basis and timestamp.
- Provenance, sync state, and retention policy.

Authorization must be enforced in the household node for every read, search, alert, export, and location lookup. AI tool descriptions and UI filtering are not security boundaries.

Separate the following roles/capabilities rather than one all-powerful "parent" role:

- Account owner / data subject.
- Household administrator (network configuration and device inventory).
- Guardian for a child's explicitly managed profile.
- Viewer for a specific shared calendar, album, or location feed.
- Guest with a time-limited, resource-specific grant.

Require explicit confirmation for sensitive exports, sharing changes, or broad searches. Audit administrative access to another person's sensitive records.

## 7. Suggested Lens boundaries and MCP tools

Possible domain boundaries:

- **Network Lens:** device inventory, DNS/security events, filtering status, and alert summaries.
- **Location Lens:** consented current location, historical location, sharing grants, and retention controls.
- **Calendar integration:** account-scoped event search and availability.
- **Email integration:** account-scoped message search and summaries.
- **Household Safety service:** correlate narrowly defined alerts across sources and present an explainable summary.

Candidate MCP operations should be narrow and permission-aware:

- `list_network_devices`
- `get_network_security_summary`
- `search_network_events` (domain-level by default; no promise of search terms)
- `list_safety_alerts` / `get_safety_alert_details`
- `get_my_location` / `get_shared_location`
- `search_location_history` (only for the caller's own or explicitly shared history)
- `list_location_shares` / `revoke_location_share`
- `search_calendar_events`
- `search_email` (account scope explicit and enforced)

Avoid a generic `get_all_household_data` operation. The assistant should request the narrowest data needed to answer a question, and the node should enforce that boundary regardless of the prompt.

## 8. Reliability, retention, and incident response

- Network logging must have bounded retention and storage quotas; DNS logs can reveal intimate interests and routines.
- Location history needs encryption at rest, strict access controls, retention limits, and tested deletion.
- OAuth tokens belong in Bitwarden Secrets Manager or another approved secret store, never logs or source control.
- Backups containing location, email, or browsing data must be encrypted and access-controlled.
- Document behavior when the PC, router, internet, Google API, or mobile device is offline.
- Keep security alerts distinct from ordinary family activity summaries.
- Provide a clear process for a household member to inspect access history, revoke a connection, and request deletion.
- Do not market the system as continuous or guaranteed child protection. It is a fallible aid, not a substitute for communication, supervision, or emergency services.

## 9. Phased exploration

1. **Identity and consent foundation:** finish the user/data-subject model, per-source grants, audit trail, and retention controls.
2. **Google Calendar read-only prototype:** connect one account, search events, and validate account-level isolation.
3. **Gmail read-only prototype:** connect one account with minimal scopes; test mailbox isolation, search, and safe summarization.
4. **Network visibility prototype:** inspect the Archer AX1450 hardware revision, firmware, operating mode, DHCP/client inventory, parental-control options, DNS configuration, and supported logs/APIs. Prototype AdGuard Home only if the router's actual DNS configuration and topology support it; validate per-device attribution and DNS-over-HTTPS/VPN bypass behavior.
5. **Network alert prototype:** begin with high-confidence malware/phishing, known exploitative destinations, and repeated security-control evasion. Use domain-level evidence only, severity thresholds, incident grouping, and a low-noise notification policy. Do not alert on ordinary educational or AI-assistant usage.
6. **Location import prototype:** test a user-initiated Google Timeline export and document exact supported formats and import limitations.
7. **Opt-in live location:** only if needed, prototype a visible mobile location-sharing app with pause/revoke controls and accuracy indicators.
8. **Household safety summaries:** correlate only approved sources, with explainable alerts and human review.

## 10. Open questions

- Which AX1450 hardware revision and firmware build are installed, and is it operating in router mode or access-point mode? Which event-log/API/export capabilities are actually exposed?
- Is domain-level network safety enough, or is there a justified need for exact search-query signals on supervised child devices?
- What age ranges, managed-device boundaries, notice, and review rules should the protective child-safety profile support?
- Which family members should be included in each location-sharing grant, and what pause/retention defaults should apply?
- Should Google Timeline import be a manual user-initiated file import, or should another consented location provider be evaluated?
- Which Google accounts/calendars/mailboxes should each user connect, and what is the minimum useful OAuth scope?
- What retention periods and audit visibility should apply to network, location, and email-derived data?

## 11. Non-goals

- Covert monitoring, keylogging, spyware, TLS interception, or hidden browser instrumentation.
- Claiming router logs reveal exact search queries or full browsing content.
- Treating AI classifications as proof of a child's intent or behavior.
- Silent or universal tracking of adults or children.
- Broad access to every household member's Gmail, calendar, or location history.
- Permanent retention of raw browsing or location history without an explicit, reviewed need.
- Autonomous disciplinary decisions based on AI alerts.
