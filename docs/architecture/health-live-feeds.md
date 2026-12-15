# Health data: sources and live-feed options

**Status:** Research draft. eClinicalWorks/Healow patient-access capabilities were checked against public vendor sources, including FHIR metadata, on 2026-12-10. Tenant-specific configuration and patient-authorized access are not recorded here.

This repository is public, so this document describes kinds of sources and platforms, not which providers any household member uses. Provider and tenant details live only in private configuration.

The Health Lens starts with file import ([ADR-0018](../adr/0018-health-lens-data-model-and-file-import.md)). This document records what automatic ("live") feeds might look like, and the manual export that works for each kind of source today.

## Summary by kind of source

| Kind of source | Platform | Live feed | Works today without approval |
|---|---|---|---|
| Health system or clinic using Epic MyChart | Epic | Patient-standalone SMART on FHIR app through Epic on FHIR | MyChart "Download My Record" or Sharing Hub: usually a PDF plus a C-CDA XML |
| Practices using eClinicalWorks / Healow | eClinicalWorks / Healow | Patient-authorized SMART on FHIR R4 where the practice enables it; tenant endpoint and scopes vary | Patient portal or records request |
| Health system on the Oracle Cerner EHR | Oracle Health | Oracle Health consumer-access FHIR R4 APIs, if the organization has enabled them | Written records request; check whether its portal has a download feature |
| Small specialty practice (psychiatry, dental, community clinic) | Varies | Unlikely: small-practice portals rarely offer patient API connections | Records request (see below) |
| Google Fit and Health Connect | Android | Health Connect companion app (Fit APIs are being retired) | Google Takeout for old Fit history |

## Epic

- A patient-facing app can be registered with Epic on FHIR (fhir.epic.com, open.epic.com). It is OAuth2 with US Core read APIs, and the patient signs in with their own MyChart login. Epic on FHIR is free to developers.
- One secondary source says a standalone patient app that only reads US Core data can be marked "Ready for Production" and is then distributed to participating Epic customers automatically. Each health system must still have its endpoint live. One vendor slide mentions a $500 per app per year listing fee for the Connection Hub; that is optional and unconfirmed.
- Not confirmed: whether Epic accepts an individual with no company as a developer, and what any given health system has enabled. Epic's TEFCA individual-access route is aimed at participating organizations, not individuals.
- Effort: moderate. An open.epic.com account, a redirect URI, an app that passes review, and a small web flow. Cost likely $0 on the basic path.

## eClinicalWorks / Healow practices

eClinicalWorks and Healow offer patient-facing portal and FHIR capabilities. Each practice controls whether its portal and FHIR interoperability features are enabled. A vendor-level capability does not establish that a particular tenant is available to an app.

The Healow endpoint directory and eClinicalWorks API disclosures describe patient-facing FHIR apps. Tenant-specific FHIR bases, organization identifiers, authorization hosts, supported scopes, and app approvals belong in private deployment configuration, not this public repository ([Healow endpoint directory](https://connect4.healow.com/apps/api/v1/fhir/activated_clinical_endpoints), [eClinicalWorks certified APIs](https://www.eclinicalworks.com/resources/certified-ehr-technology/)).

At connection time, use the tenant's SMART metadata to determine the supported scopes. The shared SMART flow requests only scopes advertised by that tenant, and sync skips queries whose scopes are unavailable.

Use the shared SMART public-client path described in [operations](../operations.md#6-common-jobs). A live tenant configuration and patient-authorized sign-in are required to verify access and import; public vendor metadata alone cannot establish either. Keep tenant endpoints, identifiers, app registration details, and patient data in private configuration.

## Oracle Cerner

- Oracle Health publishes FHIR R4 consumer-access APIs for patient-facing apps. Registering is through the Oracle Health Developer Program. API access is not charged; paid tiers cover optional services. Whether each health system must enable a given app is not stated, and forum posts suggest some organizations do.
- Which portal product a Cerner-based system runs varies and should be confirmed with that system's portal team. Oracle's portal has a "Download a Health Record" feature, but whether a given organization turned it on is unverified.

## Aggregators and national networks

- ChatGPT's health connector is reported to use the b.well network rather than connecting to MyChart directly, with reported completeness gaps. Flexpa, 1upHealth and Metriport are developer or enterprise products; no free individual tier was confirmed, and an open-source self-host option for Metriport was not confirmed.
- TEFCA Individual Access Services providers verify identity and fetch records nationally. Which ones are free to individuals, and whether any exposes an export or API, was not established. Epic says FHIR-based individual access is coming with software updates, with no date.
- Verdict: use these last, only if direct connections leave gaps.

## Small specialty practices

Under the HIPAA right of access and the Cures Act, a patient can request their designated record set electronically. Fees are limited and a response is due within about 30 days. Separately kept psychotherapy notes are excluded; ordinary progress notes and medication records are not. Expect a PDF, a CCD export, or a portal download. Portal vendors in this space rarely offer patient API connections. Mental-health records default to the sensitive tier ([ADR-0017](../adr/0017-person-accounts-guardianship-and-access-grants.md)).

## Google Fit and Health Connect

- Google says the Fit APIs, including the REST API, are being deprecated in 2026 and that new sign-ups closed in 2024. The exact shutdown date was not confirmed. Do not build on Fit.
- Health Connect is an on-device Android store with no cloud API. A small companion app that the user installs would read it with per-type permissions and send the data to the gateway over HTTPS. Sideloading for personal use probably avoids store review (unverified; see [the Health Connect app evaluation](health-connect-app-evaluation.md) and [ADR-0027](../adr/0027-android-health-connect-collection.md)).
- Google Takeout may export old Fit history as CSV and TCX files; the contents were not confirmed.

## Recommended order

1. Import manual exports now (C-CDA XML and PDFs) from every source. This is the foundation and needs no approvals.
2. Health Connect companion app, because it needs no one's permission.
3. Epic on FHIR patient app, tested against MyChart organizations.
4. Healow/eClinicalWorks patient app for participating practices, after tenant approval and confirmation of patient-authorized access.
5. Oracle Health patient app, after confirming with the organization that consumer access is enabled.
6. An aggregator or TEFCA individual-access app, only if gaps remain.

Whatever the feed, it should write through the same import and provenance path as files, so that a live connection is only a different way of delivering the same resources.
