# Mobile tracker summaries in the Health Lens

- Status: Accepted (not built yet: the gateway import endpoint is #310 and the phone collector is #261. ADR-0027 decides how the data is collected)
- Date: 2026-12-11
- Builds on: ADR-0008 (FHIR R4), ADR-0009 (ingestion provenance), ADR-0018 (Health Lens data model and file import)
- Related: #61 (mobile tracker import; Android first)

## Context

Android Health Connect exposes interval records for steps, sleep sessions and exercise sessions, and time-series samples for heart rate. Keeping every sample would create a high-volume second data store even though the Health Lens already stores versioned FHIR resources, provenance and ingest history. The Android import needs a bounded, queryable representation that keeps useful history without retaining a continuous sensor stream.

The Health Lens storage, access rules and audit path are defined by ADR-0018 and ADR-0017. Tracker imports must use those same paths. This ADR decides what the first importer keeps; it does not change the Health Lens schema or authorize a separate tracker database.

## Decision

**Initial measurements.** Import these four kinds of summaries, subject to the source providing them and the person granting the corresponding Health Connect read permission:

1. **Steps:** one total per local calendar day.
2. **Sleep:** one total duration per sleep session, including naps. Do not retain stage-by-stage intervals in the first slice.
3. **Heart rate:** one daily summary with the available minimum, mean, maximum and resting rate. Do not retain individual samples.
4. **Workouts:** one summary per exercise session, with its source activity type, start and end, duration, and available distance and energy totals. Do not retain route points.

Keep source dates and offsets/zone information needed to interpret the source interval. A missing metric stays absent; do not infer or synthesize it. The user can choose which of the four read permissions to grant. Denying one does not prevent importing the others.

**FHIR representation.** Store each summary as one versioned FHIR R4 `Observation` in `health.resource`, following ADR-0018. Use `effectivePeriod` for a daily total (the source local-day interval with its offset) and for a sleep or workout session. Use `valueQuantity` for a single quantity; use `component` quantities for the available heart-rate statistics and workout distance/energy alongside its duration. Preserve the source activity type as its original coding and display. Use LOINC or another standard coding only when the mapper can identify an exact supported concept; never guess a code. Keep original units and map UCUM units only when conversion is exact. If a source has no known standard code, keep its source system, source code and display.

Use the existing Health Connect data origin and record identifiers in the Health Lens provenance envelope for deduplication and traceability. A correction or changed summary follows ADR-0018 versioning; repeated imports of the same source record must not add a duplicate.

**No parallel or raw store.** Do not add a tracker-specific table, retain a second normalized copy, or persist the raw Health Connect payload, continuous heart-rate samples, sleep stages, or exercise routes. Only the bounded FHIR summaries and the provenance already required by the Health Lens are retained. Tracker observations follow the Health Lens authorization, audit, sharing and retention behavior in ADR-0017/0018.

**Per-person volume limit.** An import may add at most 2,500 tracker `Observation` resources per person per calendar year and at most 10 MiB of serialized tracker Observation payload for that person and year. The counters include all tracker sources and are based on distinct observations after deduplication. If an import would exceed either limit, reject the whole import with the current count/size, the limit and a next step; do not partially write that import. Existing records are not deleted to make room. Re-imports of identical observations do not count again.

**Expected volume.** A typical year has 365 step summaries, up to 365 sleep summaries, 365 daily heart-rate summaries, and approximately one workout per day: about 1,460 Observations per person per year. At a planning average of 2 KiB per serialized Observation, that is about 2.9 MiB of FHIR payload per year. The 2,500-row / 10 MiB limits leave room for more than one workout on some days, leap years, and source metadata. These are capacity estimates, not measured database sizes; PostgreSQL row, index and provenance overhead is additional. The hard payload limit is measured on serialized Observation JSON before database overhead.

## Consequences

- Chat queries can summarize daily steps, sleep, heart-rate trends and workout history without storing a sensor time series.
- Health Connect permissions remain purpose-specific, and users may import only the categories they approve.
- Providers that expose only raw samples need an importer-side aggregation step before data reaches the Health Lens.
- The annual cap and payload accounting must be enforced by the shared Health Lens ingestion path so every tracker source gets the same limits and deduplication behavior.
- If later use cases require sleep stages, raw heart-rate analysis, route maps, other metrics or longer history, a new decision must compare their value, privacy impact and storage cost before changing this model.

## References

- [FHIR R4 Observation](https://hl7.org/fhir/R4/observation.html)
- [Android Health Connect data types](https://developer.android.com/health-and-fitness/health-connect/data-types)
- [LOINC 41950-7: Number of steps in 24 hour](https://loinc.org/41950-7)
