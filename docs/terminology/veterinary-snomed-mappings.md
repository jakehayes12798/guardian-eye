# Verified veterinary SNOMED CT mappings

The mappings below were checked in the VetSCT browser against its September 30, 2026 release. The list is intentionally small; unlisted or ambiguous source values stay as entered and receive no code. The implementation and original text preservation are in `VeterinarySnomedMapper` and the pet profile's existing `Species` and `Breed` fields.

| Field | Accepted source display | Code | Preferred display |
| --- | --- | --- | --- |
| Species | Cat; Domestic cat; Felis catus | [448169003](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=448169003) | Felis catus |
| Species | Dog | [30741000009108](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=30741000009108) | Dog |
| Species | Rabbit | [88818001](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=88818001) | Rabbit |
| Breed | Domestic shorthaired cat | [15020009](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=15020009) | Domestic shorthaired cat |
| Breed | Siamese cat | [65694005](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=65694005) | Siamese cat |
| Breed | Labrador retriever | [62137007](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=62137007) | Labrador retriever |
| Breed | Golden retriever | [58108001](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=58108001) | Golden retriever |
| Breed | Beagle, Standard; Beagle, Standard dog breed | [132475005](https://vtsl.vetmed.vt.edu/TerminologyMgt/Browser/isa.cfm?SCT_ConceptID=132475005) | Beagle, Standard dog breed |

`Beagle` alone is left uncoded because the browser also lists distinct Rough and Smooth Beagle concepts. Breed input is matched against the listed terms case-insensitively after trimming; no fuzzy matching is used. FHIR keeps the supplied value in `CodeableConcept.text` and uses the verified preferred display in `Coding.display`.

## Source and license

Lookups: [VetSCT browser](https://vtsl.vetmed.vt.edu/TerminologyMgt/browser/) and its [September 30, 2026 release information](https://vtsl.vetmed.vt.edu/extension/). Each code links directly to its browser concept detail page.

VTS states that VetSCT is in the public domain for commercial and non-commercial uses consistent with the SNOMED CT license. Use and distribution of these minimal mappings remain subject to the applicable SNOMED CT affiliate license terms; this file does not reproduce terminology release content.
