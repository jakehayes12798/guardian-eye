# Fact provenance, user corrections, and conflicting sources

- Status: Accepted (implemented as sourced fact claims in the core schema across the Lenses, with `get_conflicts` and `resolve_conflict` in the Health Lens. ADR-0021 covers self-reported claims)
- Date: 2026-12-04

## Context

Data arrives from several places: vet portals, PDFs, imports read by an AI, and the household itself. Sources are sometimes wrong. A clinic portal showed a cat's birthday as the date his first appointment was booked, when the true age is about two years. Different sources can also disagree (a PDF and a portal), and a household member may know better than any source. A re-import must not silently undo a correction, and a correction must not silently hide the source's claim.

## Decision

Treat every value as a claim with a source, and keep claims instead of overwriting them.

1. **Record the claim.** Each imported or entered fact keeps its source (portal, document, or user), when it was asserted, and a link to the source document where one exists (extends ADR-0009).
2. **Precedence for the effective value:** a household correction beats any imported source; among imported sources, a more recent, more specific record beats an older or more generic one (for example a dated clinical record over a registration default). The effective value is what the tools return.
3. **Corrections stick.** A re-import that disagrees with a household correction does not change the effective value. It logs an open conflict showing the source's value next to the correction.
4. **Conflicts are surfaced, not resolved silently.** A `get_conflicts` tool lists open conflicts. A household member resolves each one: accept the source, keep the correction, or enter a new value. The decision and who made it are recorded.
5. **Uncertainty is first-class.** Fields like birth date carry an "approximate" flag; a known-wrong placeholder can be marked unknown instead of kept.
6. **Who may correct.** Any user with write access to the subject may correct its facts. Until individual authentication exists (ADR-0012), corrections are attributed to the local user.
7. **No fabrication.** An AI agent entering records from a document must record only what the document states, and must flag a value it infers.

## Consequences

- Needs a claims/assertions table in the `core` schema, plus a `Source` on each domain record. This is built after the first records are loaded; until then corrections are made directly with `update_pet`, with the reason in the pet's notes.
- Adds a small review workflow, which is the cost of trusting data from imperfect sources.
- Applies to every Lens (health, finance, pets), so it lives in `core` and not in the Pets Lens.
