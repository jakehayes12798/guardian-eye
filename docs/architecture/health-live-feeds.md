# Health data: sources and live-feed options

**Status:** Research draft. The AxessPointe/eClinicalWorks details below were checked against public provider and vendor sources, including live FHIR metadata, on 2026-12-10. GuardianEye's public app is registered; patient-authorized record access is not verified.

This repository is public, so this document describes kinds of sources and platforms, not which providers any household member uses. Provider details live only in the private database.

The Health Lens starts with file import ([ADR-0018](../adr/0018-health-lens-data-model-and-file-import.md)). This document records what automatic ("live") feeds might look like, and the manual export that works for each kind of source today.

## Summary by kind of source

| Kind of source | Platform | Live feed | Works today without approval |
|---|---|---|---|
| Health system or clinic using Epic MyChart | Epic | Patient-standalone SMART on FHIR app through Epic on FHIR | MyChart "Download My Record" or Sharing Hub: usually a PDF plus a C-CDA XML |
| AxessPointe Community Health Centers | eClinicalWorks / Healow | Patient-authorized SMART on FHIR R4 at its active Healow endpoint (verified); GuardianEye public app registered, patient consent still required | Patient portal or records request |
| Health system on the Oracle Cerner EHR | Oracle Health | Oracle Health consumer-access FHIR R4 APIs, if the organization has enabled them | Written records request; check whether its portal has a download feature |
| Small specialty practice (psychiatry, dental, community clinic) | Varies | Unlikely: small-practice portals rarely offer patient API connections | Records request (see below) |
| Google Fit and Health Connect | Android | Health Connect companion app (Fit APIs are being retired) | Google Takeout for old Fit history |

## Epic

- A patient-facing app can be registered with Epic on FHIR (fhir.epic.com, open.epic.com). It is OAuth2 with US Core read APIs, and the patient signs in with their own MyChart login. Epic on FHIR is free to developers.
- One secondary source says a standalone patient app that only reads US Core data can be marked "Ready for Production" and is then distributed to participating Epic customers automatically. Each health system must still have its endpoint live. One vendor slide mentions a $500 per app per year listing fee for the Connection Hub; that is optional and unconfirmed.
- Not confirmed: whether Epic accepts an individual with no company as a developer, and what any given health system has enabled. Epic's TEFCA individual-access route is aimed at participating organizations, not individuals.
- Effort: moderate. An open.epic.com account, a redirect URI, an app that passes review, and a small web flow. Cost likely $0 on the basic path.

## AxessPointe through eClinicalWorks / Healow

Axess Family Services identifies its patient portal as `https://mycw10.eclinicalweb.com/portal386` and says the portal is operated on eClinicalWorks and Healow platforms ([privacy policy](https://axessfamilyservices.org/privacy-policy/)). Its portal page provides access to test results and other health information.

The public Healow FHIR endpoint directory lists **Axess Pointe Community Health Inc.** (Organization `IIIHAA`) with an active FHIR R4 endpoint at `https://fhir4.healow.com/fhir/r4/IIIHAA`. Public `metadata` and SMART configuration reads on 2026-12-10 confirmed FHIR 4.0.1, a patient-facing standalone launch, public-client support, and `offline_access`. Authorization and token endpoints are hosted at `oauthserver.eclinicalworks.com`. The Healow and eClinicalWorks API disclosures describe patient-facing FHIR apps and note that practices must enable the portal and FHIR interoperability features ([Healow endpoint directory](https://connect4.healow.com/apps/api/v1/fhir/activated_clinical_endpoints), [eClinicalWorks certified APIs](https://www.eclinicalworks.com/resources/certified-ehr-technology/)).

The endpoint advertises read scopes for the Health Lens' existing patient queries for Patient, Condition, AllergyIntolerance, MedicationRequest, Observation, Immunization, Encounter, Procedure, DiagnosticReport, and DocumentReference. It does not advertise the connector's Coverage, ExplanationOfBenefit, or List scopes; the SMART flow must request only advertised scopes and skip those queries.

Use the shared SMART public-client path described in [operations](../operations.md#6-common-jobs). The endpoint is verified and GuardianEye's public app is registered, but public metadata does not verify patient sign-in, AxessPointe tenant approval, or a live record import. Those still require an authorized patient connection. Keep registration identifiers and all patient data out of this public repository.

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
- Health Connect is an on-device Android store with no cloud API. A small companion app that the user installs would read it with per-type permissions and send the data to the gateway over HTTPS. Sideloading for personal use probably avoids store review (unverified).
- Google Takeout may export old Fit history as CSV and TCX files; the contents were not confirmed.

## Recommended order

1. Import manual exports now (C-CDA XML and PDFs) from every source. This is the foundation and needs no approvals.
2. Health Connect companion app, because it needs no one's permission.
3. Epic on FHIR patient app, tested against MyChart organizations.
4. Healow/eClinicalWorks patient app for AxessPointe, after registering the public client and confirming patient-authorized access.
5. Oracle Health patient app, after confirming with the organization that consumer access is enabled.
6. An aggregator or TEFCA individual-access app, only if gaps remain.

Whatever the feed, it should write through the same import and provenance path as files, so that a live connection is only a different way of delivering the same resources.
