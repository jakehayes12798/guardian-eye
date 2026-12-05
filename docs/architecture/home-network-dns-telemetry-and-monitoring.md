# Home network monitoring and DNS telemetry

**Status:** Proposed direction; discovery findings recorded 2026-12-05  
**Scope:** Initial home-network visibility for GuardianEye, using the household TP-Link Archer AX1450 and a dedicated DNS telemetry service  
**Related architecture:** [Household safety, network awareness, location, and personal integrations](household-safety-network-location-and-google-integrations.md), home-node deployment, identity and authorization ADRs

## 1. Decision summary

Start GuardianEye's network-monitoring implementation with **home-network DNS telemetry**, collected by a dedicated resolver/listener on the household home node (currently `guardian-host`). Treat the TP-Link Archer AX1450 as the network gateway, device-inventory source, and optional policy-enforcement/reporting integration—not as GuardianEye's primary security-event pipeline.

The first deployment is intended to cover devices using the household home network. It is not intended to provide complete visibility into every device or every connection.

When children eventually have phones with cellular data so they can always contact their parents, home-router/DNS coverage will no longer be sufficient. Revisit mobile and endpoint approaches then. Do not build or deploy those more invasive integrations now merely to solve a future requirement.

### Guiding principles

- Protective, transparent, and proportionate—not covert or indiscriminate surveillance.
- Alert on meaningful, corroborated risk, not ordinary household activity.
- Keep telemetry collection, threat assessment, identity attribution, and notification policy separate.
- Preserve provider interchangeability: DNS is the initial telemetry source, not a hard dependency of the threat-analysis engine.
- No TLS interception, keylogging, spyware, hidden browser instrumentation, or collection of message contents.
- Do not claim that network DNS records prove which person was using a device or what they intended.

## 2. Household router discovery findings

The following were observed directly in the TP-Link Tether app during household discovery. They describe the current device and UI, not a supported public API contract.

### Router identity and operating state

| Property | Observed value |
|---|---|
| Model | TP-Link Archer AX1450 |
| Regional/model marking | USW |
| Hardware marking | `USW/2.6`; interpreted as hardware revision V2.6/V2.60, subject to confirmation against TP-Link's exact revision nomenclature |
| Operating mode | Wireless Router (current), not Access Point |
| Current firmware | `1.3.4 Build 20261119 rel.64829` |
| Firmware status | Tether reported firmware up to date on 2026-12-05 |

The router is operating in Wireless Router mode, so its gateway features are available in the observed configuration. Do not change router mode or firmware as part of routine discovery without explicit household-owner approval.

### Client inventory and per-device details

The Network screen showed online and offline client lists, grouped by 2.4 GHz, 5 GHz, and wired connections. At the time of the screenshot it showed four online clients (all on 5 GHz) and six offline clients. This is a point-in-time observation, not a stable household device count.

The detail view for `guardian-host` displayed:

- Current download and upload rates.
- Total traffic usage.
- A relative "Joined" time.
- A Family Member association.
- Per-device speed-limit control.
- High-priority toggle.
- Device isolation state/control.
- A device-blocking action.
- MAC address revealed by expanding additional details (do not store or expose raw MAC addresses in design docs or logs).

These fields establish that Tether's UI has useful inventory and basic live-traffic features. They do not establish an API, event stream, historical per-flow telemetry, or a supported export mechanism.

### Family profiles and policy controls

A household profile named `Test` was created during discovery and associated with `guardian-host`. The profile page showed:

- Number of associated devices and online status.
- Filtered Content.
- Internet Allowed Time.
- Time Limits.
- A profile-level internet block action.
- Usage reporting with Daily and Last 7 days views.
- A Time Spent Online graph.
- A Top Visited Websites list.

The profile UI therefore offers a way to group devices under a household profile and apply profile-level policies. Do not treat the TP-Link profile as GuardianEye's authoritative person/identity model. A profile/device association is an administrative hint; devices can be shared, reassigned, or spoofed, and a device does not prove which human used it.

#### Content filtering

The Filter Content screen offered two modes:

- **Block:** block access to specific websites.
- **Allow:** only allow access to specific websites.

It provided an Add Websites/Apps text-entry action. During manual inspection, the user observed a simple "invalid website format" validation and inferred a pattern resembling `^[a-zA-Z0-9]+[.][a-zA-Z0-9]+$`. This regex is an observation/inference about the client-side validator, **not a verified TP-Link specification**. Do not infer the router's actual matching semantics from the text box. No category-based threat classification or automatic risk scoring was visible in this screen.

Treat this as basic allow/block policy configuration, not threat intelligence.

#### Internet allowed-time schedule

The profile schedule offered Off and Custom Days, with separate entries for Sunday through Saturday. The observed screen displayed 6:00 AM–10:00 PM for each day. Time Limits was shown as Off on the profile overview.

This is an existing parental-control feature. GuardianEye does not need to duplicate or take ownership of screen-time enforcement in the initial network-monitoring phase.

#### Usage and Top Visited Websites reporting

The profile dashboard offered Daily and Last 7 days views, a Time Spent Online graph, and a Top Visited Websites section. The visible list contained domain names (including subdomains) and a duration next to each entry, with a Show More action. Examples visible during discovery included `api.honeygain.com`, `ff.honeygain.com`, `cloudflare-dns.com`, `api.anthropic.com`, `api.github.com`, `www.petsmart.com`, and `chatgpt.com`.

This is more useful than a client list alone: the router UI appears to aggregate domain-level activity by profile and display durations. However, discovery did **not** establish:

- Whether the duration represents active use, observed traffic presence, or another vendor-defined metric.
- Whether the list has precise per-visit timestamps or event-level records.
- Whether each domain can be attributed to an individual device within a multi-device profile.
- How far back the underlying data is retained.
- Whether this data is available through a supported local API, export, syslog, or other machine-readable interface.

Therefore, use this UI as an optional human-facing diagnostic/reporting source only. Do not make it a dependency for real-time alerting until a supported and stable integration is verified.

## 3. Initial telemetry architecture

### Preferred first implementation

Deploy a dedicated DNS resolver/telemetry service on `guardian-host` and configure the AX1450/DHCP network settings so household clients use it. Evaluate **Technitium DNS Server** and **AdGuard Home** as candidate implementations. Select based on reliable per-client query logs, API/export support, retention controls, operational simplicity, and the ability to preserve local device identity.

The resolver should collect the minimum useful metadata:

- Event timestamp (with clock synchronization and timezone handling).
- Client IP address observed by the resolver.
- Queried hostname/domain.
- DNS query type.
- Response/result and relevant security/block decision, where available.
- Resolver/source identifier and ingestion provenance.
- Attribution confidence after mapping the client address to a device inventory record.

Avoid retaining full packet captures or unrelated payload data. Do not collect search terms, page paths, message contents, credentials, or keystrokes.

### Processing flow

1. Household device issues a DNS query.
2. Local resolver receives and processes the query.
3. Resolver emits a structured, timestamped event or makes it available through a supported API/log interface.
4. GuardianEye ingestion normalizes the event and records source provenance.
5. Device identity resolution maps the client address to a known device, with explicit confidence and validity windows.
6. Threat intelligence and correlation evaluate the domain and event pattern.
7. Alert policy determines whether to suppress, group, digest, or notify.
8. A human-readable alert explains evidence, uncertainty, benign interpretations, and proportionate next steps.

Keep the resolver adapter separate from normalized network-event contracts and the threat-analysis engine. A future resolver or endpoint agent should be able to provide the same normalized event family without rewriting risk evaluation.

### Router and DHCP configuration

Before changing network settings, inventory the current DHCP/DNS topology and preserve a recovery path. Determine whether the AX1450 can advertise the chosen resolver to clients and whether clients actually honor it. Use DHCP reservations or another reliable inventory method where appropriate, but do not assume an IP address permanently identifies a device.

DNS failure must not take down household connectivity. Design and test a safe fallback strategy before making the new resolver the only advertised DNS server. A fallback to an external resolver can reduce visibility; document that tradeoff rather than silently treating fallback traffic as monitored.

The home PC is currently intended to remain on continuously, but it is still a general-purpose computer and can reboot, sleep, lose power, or be unavailable. The initial design must define behavior during host downtime and avoid creating a fragile single point of failure. Revisit hosting on a dedicated always-on mini PC only when justified; no additional hardware purchase is required for the initial prototype.

## 4. Coverage limits and bypasses

DNS telemetry provides domain-level signals, not full browsing visibility.

It generally cannot reveal:

- Exact search terms entered into search engines.
- URL paths, page contents, or viewed content on HTTPS sites.
- Private messages or form contents.
- Which person was physically operating a device.
- The intent behind a domain lookup.

Coverage may be incomplete when devices use DNS-over-HTTPS (DoH), DNS-over-TLS (DoT), VPNs, cellular data, hard-coded resolvers, application-specific encrypted networking, or other bypass mechanisms. Some applications also use shared infrastructure and large multi-tenant domains, making domain-level classification ambiguous.

Do not promise complete monitoring or attempt covert TLS interception to fill these gaps. Evaluate only transparent, proportionate network controls if DNS bypass becomes a material security concern. A bypass signal is not, by itself, proof of malicious intent.

## 5. Device identity and household attribution

Maintain a GuardianEye-owned device inventory and identity model. TP-Link's Family Member profile association may be imported as an optional hint if a supported interface becomes available, but it must not be treated as authoritative authorization or proof of human activity.

For each device, retain as appropriate:

- Stable internal device ID.
- Observed hostname and user-editable display name.
- Known network identifiers and their validity periods.
- DHCP/IP assignment history needed for event attribution.
- Household profile association as an external, source-qualified hint.
- Owner/manager relationship and whether the device is shared.
- Attribution confidence and reasons for uncertainty.

Handle MAC randomization, address changes, shared devices, guests, borrowed devices, and device handoffs. Do not label a person as responsible for a DNS event solely because a device is associated with their profile. Alerts should say "device associated with profile X" when that is all the evidence supports.

## 6. Threat assessment and notification policy

The DNS listener is a telemetry source, not the decision-maker. GuardianEye should independently apply threat intelligence, confidence scoring, correlation, and notification policy.

The established household preference is **exception-based alerts**:

- Do not send routine browsing reports.
- Do not alert merely because someone used an AI assistant, searched an ordinary topic, did homework, or visited a harmless site.
- Do not treat a single ambiguous domain or one category match as evidence of wrongdoing.
- Prefer known high-confidence malicious indicators, corroborated events, repetition, or meaningful patterns.
- Group related events into incidents and avoid notification floods.
- Separate urgent security/safety alerts from low-priority security digests.
- Include evidence, source, device-attribution confidence, time window, explanation of the threshold, uncertainty, plausible benign explanations, and proportionate next steps.
- Keep human review central; do not autonomously punish, confront, or label a household member.

The existing household safety architecture's alert classes (Critical, High, and Informational/security digest) remain the policy baseline. DNS event collection must not silently broaden those classes or lower thresholds.

## 7. Privacy, consent, and retention

- Explain to household members, in age-appropriate language, what network metadata is collected and why.
- Keep adult and guest devices outside child-specific monitoring policies unless their owners separately opt in.
- Collect only the domain-level metadata needed for network security and the explicitly approved safety use cases.
- Apply bounded retention, storage quotas, and tested deletion.
- Restrict raw event access; expose aggregated security findings by default.
- Audit access to sensitive network histories and administrative changes.
- Keep raw DNS logs out of ordinary AI context unless a narrowly scoped, authorized query requires them.
- Do not use the router's household profile as a substitute for explicit consent or authorization.
- Do not market the system as continuous or guaranteed child protection.

## 8. Future scope: cellular-connected phones and endpoint coverage

When children eventually receive phones with cellular data so they can always contact their parents, home-network DNS monitoring will only cover the times those devices use the household network. It will not provide visibility over cellular data or unrelated Wi-Fi networks.

That is a future design phase, not a current requirement. At that time, evaluate smarter and more appropriate options such as transparent mobile-device agents, OS-supported family safety controls, managed-device integrations, and narrow endpoint security signals. Reassess age, consent, device ownership, platform capabilities, battery impact, privacy, and emergency-contact needs before choosing an approach.

Do not build mobile agents or cellular monitoring now. Keep the normalized telemetry and identity boundaries extensible so endpoint/mobile sources can be added later without coupling them to the DNS implementation.

## 9. Implementation phases and acceptance criteria

### Phase A — Resolver evaluation

- Compare Technitium DNS Server and AdGuard Home against the requirements above.
- Verify supported API/log export and per-client attribution using the actual selected release.
- Confirm local deployment and operational requirements on `guardian-host`.
- Document retention, access controls, update strategy, and failure behavior.

### Phase B — Passive prototype

- Deploy in observation mode without changing household-wide DNS settings initially, where feasible.
- Verify timestamp accuracy, client identity mapping, query completeness, and duplicate/retry behavior.
- Test normal traffic from representative device types.
- Confirm that no raw payload or page-content inspection is occurring.
- Measure event volume and storage requirements.

### Phase C — Controlled network integration

- Back up current router/DHCP configuration and document rollback.
- Configure DHCP/DNS advertisement only after the resolver and fallback path are validated.
- Confirm clients use the intended resolver.
- Test host shutdown, reboot, internet outage, and resolver failure.
- Document known bypasses and unmonitored devices.

### Phase D — GuardianEye ingestion and alerting

- Add a provider adapter and normalized DNS event contract.
- Implement device/IP attribution with confidence and validity windows.
- Add threat-intelligence enrichment and explainable correlation.
- Implement the low-noise alert policy and bounded retention.
- Verify that benign AI, homework, shopping, and ordinary browsing do not trigger alerts.

### Acceptance criteria for the first useful release

- A DNS event can be traced to its source resolver and timestamp.
- Device attribution is evidence-based and confidence-qualified.
- Threat analysis is independent of the selected DNS provider.
- Ordinary activity does not produce notifications.
- High-confidence malicious or corroborated dangerous patterns can produce explainable alerts.
- Resolver outage does not unexpectedly strand household devices without a documented recovery path.
- Household members can understand what is collected, and sensitive logs have bounded retention and access controls.

## 10. Open questions

- Which resolver (Technitium or AdGuard Home) best fits the actual deployment and event-ingestion needs?
- What supported API/log mechanism and event schema does the selected resolver expose?
- Can the AX1450 reliably advertise the local resolver through DHCP on the current firmware?
- What fallback DNS design balances household availability with monitoring coverage?
- Which devices use encrypted DNS, VPNs, or other paths that bypass the resolver?
- What retention period is justified for raw DNS metadata versus derived security incidents?
- Can TP-Link's profile-level Top Visited Websites reporting be accessed through a supported machine-readable interface? If not, keep it as manual diagnostics only.
- When cellular-connected child phones become an actual requirement, which transparent OS/mobile controls or endpoint integrations are appropriate?

## 11. Non-goals for the initial phase

- Monitoring devices over cellular data or outside the home network.
- Installing agents on children's phones or computers.
- Collecting exact search queries, URL paths, page contents, messages, or keystrokes.
- TLS interception, covert certificates, spyware, or hidden browser instrumentation.
- Treating TP-Link's Top Visited Websites durations as precise visit timelines or real-time security events.
- Treating a device/profile association as proof of a person's identity or intent.
- Duplicating TP-Link screen-time scheduling or basic website allow/block policy.
- Replacing the existing GuardianEye threat-analysis and authorization boundaries with router-specific logic.
