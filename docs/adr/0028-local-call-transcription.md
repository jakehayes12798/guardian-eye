# Local transcription of call recordings

- Status: Proposed
- Date: 2026-12-16
- Related: #245 (recording store), #294 (phone recording intake), #295 (transcription), #60 (local model execution)
- Builds on: ADR-0009 (provenance), ADR-0017 (record-level access), ADR-0024 (mobile client)

## Context

Call recordings may contain health, financial and other highly private conversations. A hosted speech-to-text API would send the audio outside the household and create a second processor with its own retention, access and breach risks. The source recording is already stored encrypted on the household host. Transcription should not weaken that boundary.

The recordings are phone-quality audio and may be low bitrate (approximately 16 kbps mono). Published model benchmarks on clean speech do not establish accuracy on these files, names, medication terms, clinic names, speaker overlap or noisy calls. The implementation must therefore be evaluated against a small synthetic phone-quality corpus before it is treated as useful.

## Options considered

| Option | Privacy | Cost | Accuracy / compatibility | Host impact |
|---|---|---|---|---|
| Local Whisper inference on the household host | Audio stays on the host; no third-party audio transfer | No per-minute API charge; model download and host compute only | Strong general-purpose baseline; must test phone-quality audio and proper nouns | Uses CPU/GPU and memory while running; can be queued and throttled |
| Hosted transcription API | Audio leaves the household and is processed by a third party | Usually usage-priced; free tiers and retention terms can change | May offer strong accuracy and managed scaling, but performance on this exact corpus is unknown | Little local inference load; requires network and vendor availability |
| No transcription | Best privacy and no compute | No service cost | No transcript search | No host impact |

## Proposed decision

1. **Use local-only transcription for the first implementation.** Do not send recordings to a hosted speech service and do not add a cloud fallback. If local transcription is unavailable, leave the recording stored and report that transcription is pending or unavailable.
2. **Evaluate whisper.cpp first.** It supports Windows, CPU-only execution, NVIDIA GPU acceleration and quantized models, and its implementation is MIT-licensed. It can run as a bounded local process without exposing a network service. Keep the model and executable version pinned and downloaded from their upstream release/model sources. The model's own license and provenance must be retained with the deployment.
3. **Keep transcription on-demand initially.** A member with permission to read the recording explicitly requests transcription. Do not transcribe silently on upload or as a background side effect. A future opt-in queue can be considered after resource use and consent behavior are measured.
4. **Treat transcript text as derived, untrusted data.** Store it separately from the source audio, mark it machine-generated, record the engine/model/version and completion time, and never let it create structured visits, diagnoses, medications or other facts automatically.
5. **Enforce the recording's access boundary.** A transcript is readable and searchable only by a caller who can read the linked recording. It must not be included by a broader Health grant unless that grant already permits the recording. Delete the transcript in the same database transaction that deletes its recording metadata; remove temporary audio conversions after inference.
6. **Make failure safe.** A transcription failure must not change or delete the source recording. Limit concurrency, audio duration and temporary disk use; do not include transcript text or audio in logs. Search must not leak matches or snippets to callers without recording access.

## Implementation shape

- Add a transcript row keyed by recording ID with a foreign key that cascades on delete. Keep text, machine-generated marker, engine/model/version, language (when known), and generated timestamp. Do not copy the audio or its storage path into the transcript row.
- Add an explicit transcription operation that first checks the same subject/domain authorization as recording playback/listing, then invokes the local worker with a fixed executable/model configuration (never a user-supplied command or path).
- Convert supported audio to the worker's required PCM format in a private temporary directory, validate output and size, and delete temporary files in a finally path.
- Extend recording text search to include transcript text only after the caller has passed the existing recording access query. Do not return transcript text in metadata-only listing results unless the caller explicitly requests it.
- Keep transcript deletion coupled to the existing recording delete service.

## Verification required before acceptance

- Build a synthetic corpus of phone-quality mono recordings at approximately 16 kbps, with varied voices, proper nouns, numbers, silence and background noise. Do not use real household or third-party calls.
- Compare at least a small English model and one higher-accuracy candidate on word error rate, proper-noun accuracy, processing time, peak RAM/VRAM and CPU/GPU utilization. Record the model checksum and exact build/runtime.
- Confirm inference performs no outbound network requests after the model is installed.
- Verify transcript text is marked machine-generated, searchable only by authorized recording readers, omitted from unauthorized results, and deleted with the recording.
- Verify failed inference leaves the encrypted source recording intact and leaves no temporary audio behind.

## References

- whisper.cpp upstream (Windows, CPU, NVIDIA GPU, quantization and model memory notes): https://github.com/ggml-org/whisper.cpp
- faster-whisper upstream (alternative implementation and published benchmark methodology): https://github.com/SYSTRAN/faster-whisper
- OpenAI Whisper upstream: https://github.com/openai/whisper

This ADR is a proposal for owner review, not evidence that transcription has been implemented or that phone-quality accuracy has been measured.
