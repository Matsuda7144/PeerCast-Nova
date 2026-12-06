# Architecture Decision Records (ADR) Index

全 **485** 件の ADR 一覧です。追加・更新時は以下を実行して再生成してください。

```pwsh
pwsh -File scripts/update-adr-index.ps1
```

| ADR | タイトル |
| --- | --- |
| [ADR-0001](ADR-0001-PROJECT-VISION.md) | Project Vision |
| [ADR-0002](ADR-0002-CORE-UI-SEPARATION.md) | Core and UI Separation |
| [ADR-0009](ADR-0009-LICENSE.md) | License |
| [ADR-0012](ADR-0012-DOTNET-10.md) | .NET 10 LTS |
| [ADR-0013](ADR-0013-CONTROL-DATA-PLANE-SEPARATION.md) | Separate Control and Data Planes |
| [ADR-0014](ADR-0014-LEGACY-COMPATIBILITY-FIRST.md) | Legacy Compatibility First |
| [ADR-0015](ADR-0015-INDEPENDENT-PROTOCOL-IMPLEMENTATION.md) | Independent Protocol Implementation |
| [ADR-0016](ADR-0016-PROTOCOL-MODULE-AND-NO-COMMON.md) | Dedicated PCP Module and No Catch-All Common Module |
| [ADR-0017](ADR-0017-CANCELLABLE-BOUNDED-TCP-TRANSPORT.md) | Cancellable and Bounded TCP Transport |
| [ADR-0018](ADR-0018-PIPELINES-FOR-PCP-FRAMING.md) | System.IO.Pipelines for PCP Framing |
| [ADR-0019](ADR-0019-SYNCHRONOUS-FRAMING-SINK.md) | Synchronous Sink at the Framing Boundary |
| [ADR-0020](ADR-0020-NUL-PADDED-ATOM-NAMES.md) | NUL-Padded PCP Atom Names |
| [ADR-0021](ADR-0021-HTTP-503-CONTINUES-PCP-HANDSHAKE.md) | HTTP 503 Continues PCP Negotiation |
| [ADR-0022](ADR-0022-LIVE-INTEROP-REQUIRED.md) | Live Interoperability Is a Release Gate |
| [ADR-0023](ADR-0023-CHAN-CONTROL-SINK-NO-PAYLOAD.md) | Decode CHAN Control Without Retaining Packet Payload |
| [ADR-0024](ADR-0024-PCP-POSITION-UNWRAP-AND-DISCONTINUITY.md) | Unwrap PCP Positions and Report Backward Discontinuities |
| [ADR-0025](ADR-0025-AWAITED-SINGLE-PACKET-BACKPRESSURE.md) | Await One Owned Packet Before Decoding the Next Atom |
| [ADR-0026](ADR-0026-ONE-OWNER-FOR-TCP-HTTP-PCP-SESSION.md) | One Owner for the TCP, HTTP, and PCP Channel Session |
| [ADR-0027](ADR-0027-FIXED-PRIVACY-SAFE-CHANNEL-FAULTS.md) | Fixed Privacy-Safe Channel Faults |
| [ADR-0028](ADR-0028-BOUNDED-SHARED-RELAY-FANOUT.md) | Bounded Shared Relay Fan-Out |
| [ADR-0029](ADR-0029-BOUNDED-DOWNSTREAM-PCP-CHILD.md) | Bounded Downstream PCP Child |
| [ADR-0030](ADR-0030-BOUNDED-DOWNSTREAM-RELAY-SERVER.md) | Bounded Downstream Relay Server |
| [ADR-0031](ADR-0031-OWNED-RELAY-COORDINATOR-AND-FINITE-DRAIN.md) | Owned Relay Coordinator and Finite Drain |
| [ADR-0032](ADR-0032-FAULT-RESILIENT-RELAY-INGRESS-ACCOUNTING.md) | Fault-Resilient Relay Ingress Accounting |
| [ADR-0033](ADR-0033-BOUNDED-PRIVACY-SAFE-LIVE-RELAY-DIAGNOSTIC.md) | Bounded Privacy-Safe Live Relay Diagnostic |
| [ADR-0034](ADR-0034-SINGLE-COMMAND-CONTROLLED-RELAY-GATE.md) | Single-Command Controlled Relay Gate |
| [ADR-0035](ADR-0035-EXPLICIT-RELAY-READINESS.md) | Explicit Relay Readiness |
| [ADR-0036](ADR-0036-LEGACY-HTTP-RESPONSE-OBS-TEXT.md) | Legacy HTTP Response Field Octets |
| [ADR-0037](ADR-0037-BOUNDED-LATEST-WINS-PLAYBACK-INPUT.md) | Bounded Latest-Wins Playback Input |
| [ADR-0038](ADR-0038-BOUNDED-CONTENT-FREE-MEDIA-CLASSIFICATION.md) | Bounded Content-Free Media Classification |
| [ADR-0039](ADR-0039-REPLACEABLE-DECODER-LIFECYCLE.md) | Replaceable Decoder Lifecycle |
| [ADR-0040](ADR-0040-DECODER-LIFECYCLE-PROBE.md) | Decoder Lifecycle Probe |
| [ADR-0041](ADR-0041-DECODED-OUTPUT-CONTRACT.md) | Decoded Output Contract Before Decoder Selection |
| [ADR-0042](ADR-0042-DECODER-BACKEND-BOUNDARY.md) | Decoder Backend Boundary |
| [ADR-0043](ADR-0043-BACKEND-SELECTION-PROBE.md) | Backend Selection Probe |
| [ADR-0044](ADR-0044-DECODER-BACKEND-CONFORMANCE-GATE.md) | Decoder Backend Conformance Gate |
| [ADR-0045](ADR-0045-DECODER-BACKEND-PROVENANCE-POLICY.md) | Decoder Backend Provenance Policy |
| [ADR-0046](ADR-0046-DECODER-BACKEND-ACTIVATION-AUDIT.md) | Decoder Backend Activation Audit |
| [ADR-0047](ADR-0047-DECODER-BACKEND-ARTIFACT-MANIFEST.md) | Decoder Backend Artifact Manifest |
| [ADR-0048](ADR-0048-EXTERNAL-BACKEND-ARTIFACT-VERIFICATION.md) | External Backend Artifact Verification |
| [ADR-0049](ADR-0049-PINNED-FFMPEG-BACKEND-CANDIDATE.md) | Pinned FFmpeg Backend Candidate |
| [ADR-0050](ADR-0050-INSTALLED-FFMPEG-RUNTIME-INVENTORY.md) | Installed FFmpeg Runtime Inventory |
| [ADR-0051](ADR-0051-USER-PROVIDED-FFMPEG-RUNTIME.md) | User-Provided FFmpeg Runtime |
| [ADR-0052](ADR-0052-VERIFIED-FFMPEG-RUNTIME-LEASE.md) | Verified FFmpeg Runtime Lease |
| [ADR-0053](ADR-0053-FFMPEG-ABI-SYMBOL-GATE.md) | FFmpeg ABI and Symbol Gate |
| [ADR-0054](ADR-0054-NATIVE-DECODER-CONTEXT-LEASE.md) | Native Decoder Context Lease |
| [ADR-0055](ADR-0055-CODEC-PARAMETER-OWNERSHIP-BOUNDARY.md) | Codec Parameter Ownership Boundary |
| [ADR-0056](ADR-0056-NATIVE-PARAMETER-TRANSFER-BOUNDARY.md) | Native Parameter Transfer Boundary |
| [ADR-0057](ADR-0057-AVCODEC-OPEN-BOUNDARY.md) | avcodec_open2 Boundary |
| [ADR-0058](ADR-0058-PACKET-FRAME-PROCESSING-BOUNDARY.md) | Packet / Frame Processing Boundary |
| [ADR-0059](ADR-0059-CALLBACK-SCOPED-NATIVE-FRAME-BOUNDARY.md) | Callback-Scoped Native Frame Boundary |
| [ADR-0060](ADR-0060-NATIVE-FRAME-METADATA-EXTRACTION.md) | Native Frame Metadata Extraction |
| [ADR-0061](ADR-0061-CALLBACK-SCOPED-FRAME-DATA-BOUNDARY.md) | Callback-Scoped Frame Data Boundary |
| [ADR-0062](ADR-0062-MANAGED-FRAME-COPY.md) | Managed Frame Copy |
| [ADR-0063](ADR-0063-DECODED-OUTPUT-ADAPTER.md) | Decoded Output Adapter |
| [ADR-0064](ADR-0064-MANAGED-FORMAT-CONVERSION.md) | Managed Format Conversion |
| [ADR-0065](ADR-0065-AWAITED-DECODED-SINK-DELIVERY.md) | Awaited Decoded Sink Delivery |
| [ADR-0066](ADR-0066-PLAYBACK-POLICY-CLOCK-BOUNDARY.md) | Playback Policy and Clock Boundary |
| [ADR-0067](ADR-0067-BOUNDED-PLAYBACK-SCHEDULER.md) | Bounded Playback Scheduler |
| [ADR-0068](ADR-0068-RENDERER-AUDIO-SINK-BOUNDARY.md) | Renderer / Audio Sink Boundary |
| [ADR-0069](ADR-0069-WINDOWS-OUTPUT-ADAPTER-SELECTION.md) | Windows Output Adapter Selection |
| [ADR-0070](ADR-0070-WINDOWS-OUTPUT-ACTIVATION-BOUNDARY.md) | Windows Output Activation Boundary |
| [ADR-0071](ADR-0071-WINDOWS-OUTPUT-RESOURCE-BINDING-BOUNDARY.md) | Windows Output Resource Binding Boundary |
| [ADR-0072](ADR-0072-WINDOWS-OUTPUT-STREAM-INITIALIZATION-BOUNDARY.md) | Windows Output Stream Initialization Boundary |
| [ADR-0073](ADR-0073-WINDOWS-OUTPUT-BUFFER-PROCESSING-BOUNDARY.md) | Windows Output Buffer Processing Boundary |
| [ADR-0074](ADR-0074-WINDOWS-OUTPUT-SCHEDULER-ADAPTER-BOUNDARY.md) | Windows Output Scheduler Adapter Boundary |
| [ADR-0075](ADR-0075-FINITE-CONTINUOUS-PLAYBACK-PUMP-POLICY-BOUNDARY.md) | Finite Continuous Playback Pump Policy Boundary |
| [ADR-0076](ADR-0076-AV-TIMING-DECISION-BOUNDARY.md) | A/V Timing Decision Boundary |
| [ADR-0077](ADR-0077-TIMED-SCHEDULER-DISPATCH-BOUNDARY.md) | Timed Scheduler Dispatch Boundary |
| [ADR-0078](ADR-0078-LATE-ITEM-DISPOSITION-POLICY.md) | Late Item Disposition Policy Boundary |
| [ADR-0079](ADR-0079-LATE-DISPATCH-COORDINATION-BOUNDARY.md) | Late Dispatch Coordination Boundary |
| [ADR-0080](ADR-0080-LATE-RESERVATION-DISPOSITION-BOUNDARY.md) | Late Reservation Disposition Boundary |
| [ADR-0081](ADR-0081-LATE-AWARE-SCHEDULER-DECISION-BOUNDARY.md) | Late-Aware Scheduler Decision Boundary |
| [ADR-0083](ADR-0083-LATE-AWARE-TIMED-DISPATCH-BOUNDARY.md) | Late-Aware Timed Dispatch Boundary |
| [ADR-0084](ADR-0084-LATE-AWARE-CONTINUOUS-PUMP-BOUNDARY.md) | Late-Aware Continuous Pump Boundary |
| [ADR-0085](ADR-0085-audio-recovery-boundary.md) | Bounded audio recovery boundary |
| [ADR-0086](ADR-0086-recovery-aware-pump-orchestrator.md) | Recovery-aware pump orchestrator |
| [ADR-0087](ADR-0087-deadline-aware-run-budget-policy.md) | Deadline-aware Run Budget Policy |
| [ADR-0088](ADR-0088-diagnostic-playback-pipeline-integration-probe.md) | Diagnostic Playback Pipeline Integration Probe |
| [ADR-0089](ADR-0089-bounded-diagnostic-playback-fixture.md) | Bounded Diagnostic Playback Fixture |
| [ADR-0090](ADR-0090-diagnostic-fixture-adapter.md) | Diagnostic Fixture Adapter |
| [ADR-0091](ADR-0091-diagnostic-decoder-configuration.md) | Diagnostic Decoder Configuration |
| [ADR-0092](ADR-0092-diagnostic-native-parameter-transaction.md) | Diagnostic Native Parameter Transaction |
| [ADR-0093](ADR-0093-diagnostic-codec-open-transaction.md) | Diagnostic Codec-Open Transaction |
| [ADR-0094](ADR-0094-diagnostic-packet-frame-transaction.md) | Diagnostic Packet / Frame Transaction |
| [ADR-0095](ADR-0095-diagnostic-frame-metadata-transaction.md) | Diagnostic Frame Metadata Transaction |
| [ADR-0097](ADR-0097-diagnostic-managed-frame-copy-transaction.md) | Diagnostic Managed Frame Copy Transaction |
| [ADR-0098](ADR-0098-diagnostic-managed-format-conversion-transaction.md) | Diagnostic Managed Format Conversion Transaction |
| [ADR-0099](ADR-0099-diagnostic-awaited-sink-delivery-transaction.md) | Diagnostic Awaited Sink Delivery Transaction |
| [ADR-0100](ADR-0100-playback-cutover-architecture-review.md) | Playback Cutover Architecture Review |
| [ADR-0101](ADR-0101-bounded-scheduler-aggregate-byte-budget.md) | Bounded Scheduler Aggregate Byte Budget |
| [ADR-0102](ADR-0102-diagnostic-managed-frame-scheduler-ingress.md) | Diagnostic Managed Frame Scheduler Ingress |
| [ADR-0103](ADR-0103-diagnostic-scheduler-dispatch-architecture-review.md) | Diagnostic Scheduler Dispatch Architecture Review |
| [ADR-0104](ADR-0104-diagnostic-late-aware-scheduler-dispatch-transaction.md) | Diagnostic Late-aware Scheduler Dispatch Transaction |
| [ADR-0105](ADR-0105-bounded-demux-output-contract-review.md) | Bounded Demux Output Contract Review |
| [ADR-0106](ADR-0106-pure-managed-bounded-demux-output-contract.md) | Pure Managed Bounded Demux Output Contract |
| [ADR-0107](ADR-0107-first-bounded-container-parser-selection.md) | First Bounded Container Parser Selection |
| [ADR-0108](ADR-0108-pure-managed-bounded-flv-parser.md) | Pure Managed Bounded FLV v1 Parser |
| [ADR-0109](ADR-0109-parser-decoder-composition-review.md) | Parser-to-Decoder Composition Architecture Review |
| [ADR-0110](ADR-0110-flv-session-decoder-parameter-binding.md) | FLV Session Decoder-Parameter Binding |
| [ADR-0111](ADR-0111-timestamp-aware-packet-submission-architecture-review.md) | Timestamp-aware Packet Submission Architecture Review |
| [ADR-0112](ADR-0112-source-bound-opened-native-decoder-session.md) | Source-bound Opened Native Decoder Session |
| [ADR-0113](ADR-0113-avpacket-metadata-and-flush-abi-review.md) | AVPacket Metadata and Flush ABI Review |
| [ADR-0114](ADR-0114-metadata-aware-native-packet-and-flush-boundary.md) | Metadata-aware Native Packet and Flush Boundary |
| [ADR-0115](ADR-0115-finite-one-event-packet-submission-state-machine.md) | Finite One-event Packet Submission State Machine |
| [ADR-0116](ADR-0116-controlled-retained-flv-fixture-validation.md) | Controlled Retained FLV Fixture Validation |
| [ADR-0117](ADR-0117-one-event-final-eos-sequencing.md) | One-event Final EOS Sequencing |
| [ADR-0118](ADR-0118-pcp-chunk-to-flv-parser-composition.md) | PCP Chunk-to-FLV Parser Composition |
| [ADR-0119](ADR-0119-finite-awaited-pcp-to-flv-composition-boundary.md) | Finite Awaited PCP-to-FLV Composition Boundary |
| [ADR-0120](ADR-0120-bounded-decode-iteration-and-per-stream-eos-drain.md) | Bounded Decode Iteration and Per-stream EOS Drain |
| [ADR-0121](ADR-0121-source-bound-one-frame-receive-and-eos-drain.md) | Source-bound One-frame Receive and EOS Drain Boundary |
| [ADR-0122](ADR-0122-awaited-decoded-completion-composition.md) | Awaited Decoded Completion Composition |
| [ADR-0123](ADR-0123-finite-awaited-decoded-completion-composition.md) | Finite Awaited Decoded Completion Composition |
| [ADR-0124](ADR-0124-decoded-completion-transfer-scheduler-ingress.md) | Decoded Completion Transfer and Scheduler Ingress |
| [ADR-0125](ADR-0125-one-shot-decoded-completion-scheduler-ingress-boundary.md) | One-shot Decoded Completion Scheduler Ingress Boundary |
| [ADR-0126](ADR-0126-generation-matched-scheduler-delivery-output-lifecycle.md) | Generation-matched Scheduler Delivery and Output Lifecycle |
| [ADR-0127](ADR-0127-finite-generation-matched-scheduler-delivery-output-lifecycle-boundary.md) | Finite Generation-matched Scheduler Delivery and Output Lifecycle Boundary |
| [ADR-0128](ADR-0128-production-decoder-generation-factory-activation-review.md) | Production Decoder Generation Factory and Activation Review |
| [ADR-0129](ADR-0129-policy-gated-production-decoder-generation-factory-boundary.md) | Policy-gated Production Decoder Generation Factory Boundary |
| [ADR-0130](ADR-0130-production-generation-ingress-replacement-composition-review.md) | Production Generation Ingress and Replacement Composition Review |
| [ADR-0131](ADR-0131-finite-production-generation-ingress-replacement-composition-boundary.md) | Finite Production Generation Ingress and Replacement Composition Boundary |
| [ADR-0132](ADR-0132-ffmpeg-candidate-license-backend-registration-distribution-review.md) | FFmpeg Candidate License, Backend Registration, and Distribution Review |
| [ADR-0133](ADR-0133-external-lgpl-runtime-compliance-user-replacement-boundary.md) | External LGPL Runtime Compliance and User Replacement Boundary |
| [ADR-0134](ADR-0134-approved-external-runtime-windows-lifecycle-activation-review.md) | Approved External Runtime and Windows Lifecycle Activation Review |
| [ADR-0135](ADR-0135-finite-approved-external-runtime-windows-lifecycle-activation-boundary.md) | Finite Approved External Runtime and Windows Lifecycle Activation Boundary |
| [ADR-0136](ADR-0136-controlled-retained-fixture-production-activation-validation.md) | Controlled Retained-Fixture Production Activation Validation |
| [ADR-0137](ADR-0137-approved-ffmpeg-candidate-manifest-refresh.md) | Approved FFmpeg Candidate Manifest Refresh |
| [ADR-0138](ADR-0138-controlled-windows-video-audio-output-validation-review.md) | Controlled Windows Video／Audio Output Validation Review |
| [ADR-0139](ADR-0139-controlled-physical-windows-output-evidence-admission-boundary.md) | Controlled Physical Windows Output Evidence Admission Boundary |
| [ADR-0140](ADR-0140-system-native-windows-output-evidence-capture.md) | System Native Windows Output Evidence Capture |
| [ADR-0141](ADR-0141-application-owned-windows-physical-runner-harness.md) | Application-Owned Windows Physical Runner Harness |
| [ADR-0142](ADR-0142-explicit-controlled-windows-physical-run-composition.md) | Explicit Controlled Windows Physical Run Composition |
| [ADR-0143](ADR-0143-independent-physical-run-record-admission.md) | Independent Physical Video／Audio Run Record Admission |
| [ADR-0144](ADR-0144-explicit-decoder-packet-time-base-propagation.md) | Explicit Decoder Packet Time-Base Propagation |
| [ADR-0145](ADR-0145-production-timing-presentation-origin.md) | Production Timing Presentation Origin |
| [ADR-0146](ADR-0146-bounded-physical-output-observation-hold.md) | Bounded Physical Output Observation Hold |
| [ADR-0147](ADR-0147-single-physical-run-record-preflight.md) | Single Physical Run Record Preflight |
| [ADR-0148](ADR-0148-video-gated-controlled-audio-run.md) | Video-Gated Controlled Audio Run |
| [ADR-0149](ADR-0149-controlled-known-audio-tone-probe.md) | Controlled Known-Audio Tone Probe |
| [ADR-0150](ADR-0150-controlled-known-pattern-windows-output-probe.md) | Controlled Known-Pattern Windows Output Probe |
| [ADR-0151](ADR-0151-controlled-d3d11-texture-copy-output-probe.md) | Controlled D3D11 Texture-copy Output Probe |
| [ADR-0152](ADR-0152-controlled-decoded-audio-slice-probe.md) | Controlled Decoded-Audio Slice Probe |
| [ADR-0153](ADR-0153-bounded-canonical-audio-coalescer.md) | Bounded canonical audio coalescer |
| [ADR-0154](ADR-0154-controlled-four-frame-audio-validation.md) | Controlled four-frame audio validation |
| [ADR-0155](ADR-0155-controlled-audio-retained-timing-resume.md) | Controlled audio retained timing resume |
| [ADR-0156](ADR-0156-controlled-audio-delivery-result-diagnostic.md) | Controlled audio delivery-result diagnostic |
| [ADR-0157](ADR-0157-controlled-audio-fixed-kind-scheduler-reservation.md) | Controlled Audio Fixed-Kind Scheduler Reservation |
| [ADR-0159](ADR-0159-non-perturbing-controlled-audio-render-evidence.md) | Non-perturbing controlled audio render evidence |
| [ADR-0160](ADR-0160-shared-windows-application-ownership-boundary.md) | Shared Windows Application Ownership Boundary |
| [ADR-0161](ADR-0161-user-facing-windows-startup-composition.md) | User-facing Windows Startup Composition |
| [ADR-0162](ADR-0162-bounded-legal-about-projection.md) | Bounded Legal/About Projection |
| [ADR-0163](ADR-0163-framework-dependent-windows-portable-package.md) | Framework-dependent Windows Portable Package |
| [ADR-0164](ADR-0164-installer-signing-update-boundary-review.md) | Installer, Signing, and Update Boundary Review |
| [ADR-0165](ADR-0165-controlled-audio-observed-timing-resume.md) | Controlled audio observed timing resume |
| [ADR-0166](ADR-0166-completed-render-evidence-paired-admission.md) | Completed Render Evidence Paired Admission |
| [ADR-0167](ADR-0167-opt-in-decoded-buffer-duration-cutoff.md) | Opt-in Decoded-buffer Duration Cutoff |
| [ADR-0168](ADR-0168-non-native-application-information-entrypoint.md) | Non-native Application Information Entrypoint |
| [ADR-0169](ADR-0169-sample-derived-audio-duration-accounting.md) | Sample-derived Audio Duration Accounting |
| [ADR-0170](ADR-0170-audio-scoped-decoded-duration-cutoff.md) | Audio-scoped Decoded-duration Cutoff |
| [ADR-0171](ADR-0171-default-production-audio-duration-cutoff.md) | Default Production Audio-duration Cutoff |
| [ADR-0172](ADR-0172-opened-decoder-discontinuity-flush-boundary.md) | Opened-decoder Discontinuity Flush Boundary |
| [ADR-0173](ADR-0173-bounded-iso-bmff-box-header-parser.md) | Bounded ISO BMFF Box-header Parser |
| [ADR-0174](ADR-0174-container-bounded-iso-bmff-box-traversal.md) | Container-bounded ISO BMFF Box Traversal |
| [ADR-0175](ADR-0175-bounded-iso-bmff-file-type-box-parser.md) | Bounded ISO BMFF File-type Box Parser |
| [ADR-0176](ADR-0176-bounded-iso-bmff-full-box-header-parser.md) | Bounded ISO BMFF FullBox-header Parser |
| [ADR-0177](ADR-0177-iso-bmff-movie-header-timing-projection.md) | ISO BMFF Movie-header Timing Projection |
| [ADR-0178](ADR-0178-iso-bmff-media-header-timing-language-projection.md) | ISO BMFF Media-header Timing and Language Projection |
| [ADR-0179](ADR-0179-iso-bmff-handler-reference-classification.md) | ISO BMFF Handler-reference Classification |
| [ADR-0180](ADR-0180-iso-bmff-track-header-identity-projection.md) | ISO BMFF Track-header Identity Projection |
| [ADR-0181](ADR-0181-bounded-iso-bmff-sample-description-entry-list.md) | Bounded ISO BMFF Sample-description Entry List |
| [ADR-0182](ADR-0182-bounded-iso-bmff-time-to-sample-table.md) | Bounded ISO BMFF Time-to-sample Table |
| [ADR-0183](ADR-0183-bounded-iso-bmff-composition-time-table.md) | Bounded ISO BMFF Composition-time Table |
| [ADR-0184](ADR-0184-bounded-iso-bmff-sample-size-table.md) | Bounded ISO BMFF Sample-size Table |
| [ADR-0185](ADR-0185-bounded-iso-bmff-sample-to-chunk-table.md) | Bounded ISO BMFF Sample-to-chunk Table |
| [ADR-0186](ADR-0186-bounded-iso-bmff-chunk-offset-table.md) | Bounded ISO BMFF Chunk-offset Table |
| [ADR-0187](ADR-0187-bounded-iso-bmff-large-chunk-offset-table.md) | Bounded ISO BMFF Large Chunk-offset Table |
| [ADR-0188](ADR-0188-bounded-iso-bmff-sync-sample-table.md) | Bounded ISO BMFF Sync-sample Table |
| [ADR-0189](ADR-0189-bounded-iso-bmff-compact-sample-size-table.md) | Bounded ISO BMFF Compact Sample-size Table |
| [ADR-0190](ADR-0190-bounded-iso-bmff-sample-dependency-type-table.md) | Bounded ISO BMFF Sample-dependency Type Table |
| [ADR-0191](ADR-0191-bounded-iso-bmff-partial-sync-sample-table.md) | Bounded ISO BMFF Partial-sync Sample Table |
| [ADR-0192](ADR-0192-iso-bmff-sample-count-and-size-table-reconciliation.md) | ISO BMFF Sample-count and Size-table Reconciliation |
| [ADR-0193](ADR-0193-iso-bmff-composition-sample-count-reconciliation.md) | ISO BMFF Composition Sample-count Reconciliation |
| [ADR-0194](ADR-0194-iso-bmff-dependency-sample-count-reconciliation.md) | ISO BMFF Dependency Sample-count Reconciliation |
| [ADR-0195](ADR-0195-iso-bmff-sync-sample-range-reconciliation.md) | ISO BMFF Sync-sample Range Reconciliation |
| [ADR-0196](ADR-0196-iso-bmff-partial-sync-sample-range-reconciliation.md) | ISO BMFF Partial-sync Sample Range Reconciliation |
| [ADR-0197](ADR-0197-iso-bmff-chunk-table-reconciliation.md) | ISO BMFF Chunk-table Reconciliation |
| [ADR-0198](ADR-0198-iso-bmff-chunk-sample-count-reconciliation.md) | ISO BMFF Chunk Sample-count Reconciliation |
| [ADR-0199](ADR-0199-iso-bmff-sample-description-index-reconciliation.md) | ISO BMFF Sample-description Index Reconciliation |
| [ADR-0200](ADR-0200-bounded-iso-bmff-chunk-run-lookup.md) | Bounded ISO BMFF Chunk-run Lookup |
| [ADR-0201](ADR-0201-bounded-iso-bmff-chunk-offset-lookup.md) | Bounded ISO BMFF Chunk-offset Lookup |
| [ADR-0202](ADR-0202-bounded-iso-bmff-sample-chunk-lookup.md) | Bounded ISO BMFF Sample-to-chunk Lookup |
| [ADR-0203](ADR-0203-bounded-iso-bmff-sample-size-lookup.md) | Bounded ISO BMFF Sample-size Lookup |
| [ADR-0204](ADR-0204-bounded-iso-bmff-sample-byte-range-lookup.md) | Bounded ISO BMFF Sample Byte-range Lookup |
| [ADR-0205](ADR-0205-bounded-iso-bmff-sample-file-bounds-validation.md) | Bounded ISO BMFF Sample File-bounds Validation |
| [ADR-0206](ADR-0206-bounded-iso-bmff-sample-media-data-containment.md) | Bounded ISO BMFF Sample Media-data Containment |
| [ADR-0207](ADR-0207-bounded-iso-bmff-sample-media-data-lookup.md) | Bounded ISO BMFF Sample Media-data Lookup |
| [ADR-0208](ADR-0208-bounded-iso-bmff-sample-decode-time-lookup.md) | Bounded ISO BMFF Sample Decode-time Lookup |
| [ADR-0209](ADR-0209-bounded-iso-bmff-sample-composition-offset-lookup.md) | Bounded ISO BMFF Sample Composition-offset Lookup |
| [ADR-0210](ADR-0210-exact-iso-bmff-sample-presentation-time-lookup.md) | Exact ISO BMFF Sample Presentation-time Lookup |
| [ADR-0211](ADR-0211-bounded-iso-bmff-media-time-conversion.md) | Bounded ISO BMFF Media-time Conversion |
| [ADR-0212](ADR-0212-bounded-iso-bmff-sample-presentation-interval-conversion.md) | Bounded ISO BMFF Sample Presentation-interval Conversion |
| [ADR-0213](ADR-0213-bounded-iso-bmff-edit-list-parser.md) | Bounded ISO BMFF Edit-list Parser |
| [ADR-0214](ADR-0214-bounded-iso-bmff-edit-segment-lookup.md) | Bounded ISO BMFF Edit-segment Lookup |
| [ADR-0215](ADR-0215-exact-normal-rate-iso-bmff-edit-time-mapping.md) | Exact Normal-rate ISO BMFF Edit-time Mapping |
| [ADR-0216](ADR-0216-iso-bmff-edit-track-duration-reconciliation.md) | ISO BMFF Edit and Track-duration Reconciliation |
| [ADR-0217](ADR-0217-exact-normal-rate-iso-bmff-edit-interval-projection.md) | Exact Normal-rate ISO BMFF Edit-interval Projection |
| [ADR-0218](ADR-0218-bounded-iso-bmff-sample-edit-overlap-lookup.md) | Bounded ISO BMFF Sample/edit Overlap Lookup |
| [ADR-0219](ADR-0219-exact-rational-iso-bmff-sample-edit-movie-overlap.md) | Exact Rational ISO BMFF Sample/edit Movie Overlap |
| [ADR-0220](ADR-0220-complete-sample-iso-bmff-edit-admission.md) | Complete-sample ISO BMFF Edit Admission |
| [ADR-0221](ADR-0221-bounded-iso-bmff-edited-sample-admission-lookup.md) | Bounded ISO BMFF Edited-sample Admission Lookup |
| [ADR-0222](ADR-0222-bounded-iso-bmff-edited-sample-byte-range.md) | Bounded ISO BMFF Edited-sample Byte Range |
| [ADR-0223](ADR-0223-bounded-iso-bmff-edited-sample-media-data.md) | Bounded ISO BMFF Edited-sample Media-data Association |
| [ADR-0224](ADR-0224-bounded-iso-bmff-edited-sample-payload-view.md) | Bounded ISO BMFF Edited-sample Payload View |
| [ADR-0225](ADR-0225-bounded-owned-iso-bmff-edited-sample-payload.md) | Bounded Owned ISO BMFF Edited-sample Payload |
| [ADR-0226](ADR-0226-iso-bmff-edited-sample-packet-candidate.md) | ISO BMFF Edited-sample Packet Candidate |
| [ADR-0227](ADR-0227-iso-bmff-edited-sample-description-selection.md) | ISO BMFF Edited-sample Description Selection |
| [ADR-0228](ADR-0228-bounded-iso-bmff-visual-sample-entry.md) | Bounded ISO BMFF Visual Sample Entry |
| [ADR-0229](ADR-0229-bounded-iso-bmff-audio-sample-entry.md) | Bounded ISO BMFF Audio Sample Entry |
| [ADR-0230](ADR-0230-bounded-iso-bmff-avc-decoder-configuration.md) | Bounded ISO BMFF AVC Decoder Configuration |
| [ADR-0231](ADR-0231-bounded-iso-bmff-mpeg4-descriptor-header.md) | Bounded ISO BMFF MPEG-4 Descriptor Header |
| [ADR-0232](ADR-0232-bounded-iso-bmff-avc-sample-framing.md) | Bounded ISO BMFF AVC Sample Framing |
| [ADR-0233](ADR-0233-bounded-iso-bmff-elementary-stream-descriptor.md) | Bounded ISO BMFF Elementary Stream Descriptor |
| [ADR-0234](ADR-0234-bounded-iso-bmff-decoder-config-descriptor.md) | Bounded ISO BMFF Decoder Config Descriptor |
| [ADR-0235](ADR-0235-bounded-iso-bmff-audio-specific-config-header.md) | Bounded ISO BMFF Audio Specific Config Header |
| [ADR-0236](ADR-0236-bounded-iso-bmff-ga-specific-config.md) | Bounded ISO BMFF GA Specific Config |
| [ADR-0237](ADR-0237-bounded-iso-bmff-sl-config-descriptor.md) | Bounded ISO BMFF SL Config Descriptor |
| [ADR-0238](ADR-0238-bounded-iso-bmff-explicit-sbr-ps-extension.md) | Bounded ISO BMFF Explicit SBR/PS Extension |
| [ADR-0239](ADR-0239-bounded-iso-bmff-explicit-extension-ga-composition.md) | Bounded ISO BMFF Explicit-extension GA Composition |
| [ADR-0240](ADR-0240-bounded-iso-bmff-implicit-sbr-sync-extension.md) | Bounded ISO BMFF Implicit SBR Sync Extension |
| [ADR-0241](ADR-0241-bounded-iso-bmff-implicit-ps-sync-extension.md) | Bounded ISO BMFF Implicit PS Sync Extension |
| [ADR-0242](ADR-0242-bounded-iso-bmff-avc-nal-unit-classification.md) | Bounded ISO BMFF AVC NAL-unit Classification |
| [ADR-0243](ADR-0243-bounded-iso-bmff-avc-parameter-set-prefix-plan.md) | Bounded ISO BMFF AVC Parameter-set Prefix Plan |
| [ADR-0244](ADR-0244-bounded-iso-bmff-avc-length-prefixed-payload-materialization.md) | Bounded ISO BMFF AVC Length-prefixed Payload Materialization |
| [ADR-0245](ADR-0245-bounded-iso-bmff-avc-annex-b-payload-materialization.md) | Bounded ISO BMFF AVC Annex-B Payload Materialization |
| [ADR-0246](ADR-0246-bounded-iso-bmff-avc-sample-only-annex-b-materialization.md) | Bounded ISO BMFF AVC Sample-only Annex-B Materialization |
| [ADR-0247](ADR-0247-explicit-iso-bmff-avc-payload-selection.md) | Explicit ISO BMFF AVC Payload Selection |
| [ADR-0248](ADR-0248-explicit-iso-bmff-avc-decoder-payload-requirements.md) | Explicit ISO BMFF AVC Decoder-payload Requirements |
| [ADR-0249](ADR-0249-bounded-iso-bmff-avc-payload-composition.md) | Bounded ISO BMFF AVC Payload Composition |
| [ADR-0250](ADR-0250-bounded-iso-bmff-ga-specific-config-prefix.md) | Bounded ISO BMFF GA Specific Config Prefix |
| [ADR-0251](ADR-0251-bounded-iso-bmff-program-config-element-header.md) | Bounded ISO BMFF Program Config Element Header |
| [ADR-0252](ADR-0252-bounded-iso-bmff-program-config-element.md) | Bounded ISO BMFF Program Config Element |
| [ADR-0253](ADR-0253-bounded-iso-bmff-program-config-channel-topology.md) | Bounded ISO BMFF Program Config Channel Topology |
| [ADR-0254](ADR-0254-bounded-iso-bmff-pce-aware-ga-specific-config-composition.md) | Bounded ISO BMFF PCE-Aware GA Specific Config Composition |
| [ADR-0255](ADR-0255-bounded-iso-bmff-er-audio-post-config.md) | Bounded ISO BMFF ER Audio Post Config |
| [ADR-0256](ADR-0256-bounded-iso-bmff-er-implicit-sbr-ps-sync-extension.md) | Bounded ISO BMFF ER Implicit SBR/PS Sync Extension |
| [ADR-0257](ADR-0257-bounded-iso-bmff-aac-core-format-facts.md) | Bounded ISO BMFF AAC Core Format Facts |
| [ADR-0258](ADR-0258-bounded-iso-bmff-aac-extension-signalling-facts.md) | Bounded ISO BMFF AAC Extension Signalling Facts |
| [ADR-0259](ADR-0259-bounded-iso-bmff-aac-decoder-format-intent.md) | Bounded ISO BMFF AAC Decoder Format Intent |
| [ADR-0260](ADR-0260-bounded-iso-bmff-aac-decoder-extradata.md) | Bounded ISO BMFF AAC Decoder Extradata |
| [ADR-0261](ADR-0261-bounded-iso-bmff-aac-ffmpeg-codec-parameters-input.md) | Bounded ISO BMFF AAC FFmpeg Codec Parameters Input |
| [ADR-0262](ADR-0262-bounded-iso-bmff-aac-managed-codec-parameters.md) | Bounded ISO BMFF AAC Managed Codec Parameters |
| [ADR-0263](ADR-0263-bounded-iso-bmff-aac-parameter-transfer-plan.md) | Bounded ISO BMFF AAC Parameter Transfer Plan |
| [ADR-0264](ADR-0264-bounded-iso-bmff-program-config-channel-slot-map.md) | Bounded ISO BMFF Program Config Channel Slot Map |
| [ADR-0265](ADR-0265-bounded-iso-bmff-aac-transfer-symbol-coverage.md) | Bounded ISO BMFF AAC Transfer Symbol Coverage |
| [ADR-0266](ADR-0266-bounded-iso-bmff-aac-declared-decoder-capability-binding.md) | Bounded ISO BMFF AAC Declared Decoder Capability Binding |
| [ADR-0267](ADR-0267-bounded-iso-bmff-er-audio-protection-requirement.md) | Bounded ISO BMFF ER Audio Protection Requirement |
| [ADR-0268](ADR-0268-bounded-iso-bmff-aac-managed-decoder-preparation.md) | Bounded ISO BMFF AAC Managed Decoder Preparation |
| [ADR-0269](ADR-0269-bounded-iso-bmff-aac-sample-entry-consistency-facts.md) | Bounded ISO BMFF AAC Sample Entry Consistency Facts |
| [ADR-0270](ADR-0270-explicit-iso-bmff-aac-sample-entry-consistency-policy.md) | Explicit ISO BMFF AAC Sample Entry Consistency Policy |
| [ADR-0271](ADR-0271-bounded-iso-bmff-aac-sample-entry-managed-decoder-preparation.md) | Bounded ISO BMFF AAC Sample-Entry Managed Decoder Preparation |
| [ADR-0272](ADR-0272-explicit-iso-bmff-program-config-speaker-position-assignment.md) | Explicit ISO BMFF Program Config Speaker-Position Assignment |
| [ADR-0273](ADR-0273-bounded-iso-bmff-er-error-protection-specific-config-prefix.md) | Bounded ISO BMFF ER Error Protection Specific Config Prefix |
| [ADR-0274](ADR-0274-bounded-iso-bmff-er-error-protection-first-set-header.md) | Bounded ISO BMFF ER Error Protection First-Set Header |
| [ADR-0275](ADR-0275-bounded-iso-bmff-er-error-protection-first-class.md) | Bounded ISO BMFF ER Error Protection First Class |
| [ADR-0276](ADR-0276-bounded-iso-bmff-er-error-protection-first-set.md) | Bounded ISO BMFF ER Error Protection First Set |
| [ADR-0277](ADR-0277-bounded-iso-bmff-er-error-protection-second-set-header.md) | Bounded ISO BMFF ER Error Protection Second-Set Header |
| [ADR-0278](ADR-0278-bounded-iso-bmff-er-error-protection-second-set-first-class.md) | Bounded ISO BMFF ER Error Protection Second-Set First Class |
| [ADR-0279](ADR-0279-bounded-iso-bmff-er-error-protection-second-set.md) | Bounded ISO BMFF ER Error Protection Second Set |
| [ADR-0280](ADR-0280-bounded-iso-bmff-er-error-protection-third-set-header.md) | Bounded ISO BMFF ER Error Protection Third-Set Header |
| [ADR-0281](ADR-0281-bounded-iso-bmff-er-error-protection-third-set-first-class.md) | Bounded ISO BMFF ER Error Protection Third-Set First Class |
| [ADR-0282](ADR-0282-bounded-iso-bmff-er-error-protection-third-set.md) | Bounded ISO BMFF ER Error Protection Third Set |
| [ADR-0283](ADR-0283-bounded-iso-bmff-er-error-protection-predefined-sets.md) | Bounded ISO BMFF ER Error Protection Predefined Sets |
| [ADR-0284](ADR-0284-bounded-iso-bmff-er-error-protection-header-protection.md) | Bounded ISO BMFF ER Error Protection Header Protection |
| [ADR-0285](ADR-0285-bounded-iso-bmff-er-error-protection-specific-config.md) | Bounded ISO BMFF ER Error Protection Specific Config |
| [ADR-0286](ADR-0286-bounded-iso-bmff-er-direct-mapping.md) | Bounded ISO BMFF ER Direct Mapping |
| [ADR-0287](ADR-0287-explicit-iso-bmff-er-direct-mapping-admission.md) | Explicit ISO BMFF ER Direct-Mapping Admission |
| [ADR-0288](ADR-0288-bounded-iso-bmff-er-configuration-admission.md) | Bounded ISO BMFF ER Configuration Admission |
| [ADR-0289](ADR-0289-bounded-iso-bmff-er-aac-managed-decoder-preparation.md) | Bounded ISO BMFF ER AAC Managed Decoder Preparation |
| [ADR-0290](ADR-0290-bounded-iso-bmff-program-config-waveformat-channel-layout.md) | Bounded ISO BMFF Program Config WaveFormat Channel Layout |
| [ADR-0291](ADR-0291-bounded-iso-bmff-program-config-channel-reorder-plan.md) | Bounded ISO BMFF Program Config Channel Reorder Plan |
| [ADR-0292](ADR-0292-bounded-iso-bmff-program-config-aac-managed-decoder-preparation.md) | Bounded ISO BMFF Program Config AAC Managed Decoder Preparation |
| [ADR-0293](ADR-0293-bounded-iso-bmff-program-config-interleaved-pcm-reorder.md) | Bounded ISO BMFF Program Config Interleaved PCM Reorder |
| [ADR-0294](ADR-0294-bounded-iso-bmff-program-config-aac-channel-layout-requirement.md) | Bounded ISO BMFF Program Config AAC Channel Layout Requirement |
| [ADR-0295](ADR-0295-bounded-iso-bmff-program-config-aac-channel-layout-symbol-coverage.md) | Bounded ISO BMFF Program Config AAC Channel Layout Symbol Coverage |
| [ADR-0296](ADR-0296-bounded-iso-bmff-program-config-aac-explicit-layout-preparation.md) | Bounded ISO BMFF Program Config AAC Explicit Layout Preparation |
| [ADR-0297](ADR-0297-bounded-iso-bmff-admitted-er-implicit-sbr-ps-sync-extension.md) | Bounded ISO BMFF Admitted ER Implicit SBR/PS Sync Extension |
| [ADR-0298](ADR-0298-bounded-iso-bmff-admitted-er-aac-decoder-format-intent.md) | Bounded ISO BMFF Admitted ER AAC Decoder Format Intent |
| [ADR-0299](ADR-0299-bounded-iso-bmff-admitted-er-aac-managed-decoder-preparation.md) | Bounded ISO BMFF Admitted ER AAC Managed Decoder Preparation |
| [ADR-0300](ADR-0300-bounded-iso-bmff-codec-packet-projection.md) | Bounded ISO BMFF Codec Packet Projection |
| [ADR-0301](ADR-0301-bounded-iso-bmff-track-codec-packet.md) | Bounded ISO BMFF Track Codec Packet |
| [ADR-0302](ADR-0302-bounded-iso-bmff-movie-track-codec-packet.md) | Bounded ISO BMFF Movie-Timescale-Bound Track Codec Packet |
| [ADR-0303](ADR-0303-bounded-iso-bmff-movie-codec-packet-index.md) | Bounded ISO BMFF Movie Codec Packet Index |
| [ADR-0304](ADR-0304-explicit-iso-bmff-movie-codec-stream-selection.md) | Explicit ISO BMFF Movie Codec Stream Selection |
| [ADR-0305](ADR-0305-bounded-iso-bmff-movie-codec-packet-event-projection.md) | Bounded ISO BMFF Movie Codec Packet Event Projection |
| [ADR-0306](ADR-0306-exact-iso-bmff-movie-codec-packet-event-order.md) | Exact ISO BMFF Movie Codec Packet Event Order |
| [ADR-0307](ADR-0307-exact-iso-bmff-movie-codec-packet-event-time.md) | Exact ISO BMFF Movie Codec Packet Event Time |
| [ADR-0308](ADR-0308-bounded-iso-bmff-movie-codec-packet-event-queue-snapshot.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Snapshot |
| [ADR-0309](ADR-0309-bounded-iso-bmff-movie-codec-packet-event-queue-cursor.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Cursor |
| [ADR-0310](ADR-0310-exact-iso-bmff-movie-codec-packet-event-queue-acknowledgement.md) | Exact ISO BMFF Movie Codec Packet Event Queue Acknowledgement |
| [ADR-0311](ADR-0311-exact-iso-bmff-movie-codec-packet-event-queue-clock-time.md) | Exact ISO BMFF Movie Codec Packet Event Queue Clock Time |
| [ADR-0312](ADR-0312-caller-explicit-iso-bmff-movie-codec-packet-event-queue-integral-clock-time.md) | Caller-Explicit ISO BMFF Movie Codec Packet Event Queue Integral Clock Time |
| [ADR-0313](ADR-0313-caller-explicit-iso-bmff-movie-codec-packet-event-queue-clock-origin.md) | Caller-Explicit ISO BMFF Movie Codec Packet Event Queue Clock Origin |
| [ADR-0314](ADR-0314-bounded-iso-bmff-movie-codec-packet-event-queue-deadline.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Deadline |
| [ADR-0315](ADR-0315-caller-explicit-iso-bmff-movie-codec-packet-event-queue-deadline-observation.md) | Caller-Explicit ISO BMFF Movie Codec Packet Event Queue Deadline Observation |
| [ADR-0316](ADR-0316-caller-explicit-iso-bmff-movie-codec-packet-event-queue-dispatch-eligibility.md) | Caller-Explicit ISO BMFF Movie Codec Packet Event Queue Dispatch Eligibility |
| [ADR-0317](ADR-0317-bounded-iso-bmff-movie-codec-packet-event-queue-dispatch-candidate-selection.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Dispatch Candidate Selection |
| [ADR-0318](ADR-0318-explicit-iso-bmff-movie-codec-packet-event-queue-dispatch-target-set.md) | Explicit ISO BMFF Movie Codec Packet Event Queue Dispatch Target Set |
| [ADR-0319](ADR-0319-exact-iso-bmff-movie-codec-packet-event-queue-dispatch-target-binding.md) | Exact ISO BMFF Movie Codec Packet Event Queue Dispatch Target Binding |
| [ADR-0320](ADR-0320-bounded-iso-bmff-movie-codec-packet-event-queue-dispatch-request-projection.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Dispatch Request Projection |
| [ADR-0321](ADR-0321-explicit-iso-bmff-movie-codec-packet-event-queue-dispatch-target-capability-set.md) | Explicit ISO BMFF Movie Codec Packet Event Queue Dispatch Target Capability Set |
| [ADR-0322](ADR-0322-bounded-iso-bmff-movie-codec-packet-event-queue-dispatch-target-resolution.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Dispatch Target Resolution |
| [ADR-0323](ADR-0323-explicit-iso-bmff-movie-codec-packet-event-queue-dispatch-runtime-target-registry.md) | Explicit ISO BMFF Movie Codec Packet Event Queue Dispatch Runtime Target Registry |
| [ADR-0324](ADR-0324-bounded-iso-bmff-movie-codec-packet-event-queue-dispatch-runtime-target-lookup.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Dispatch Runtime Target Lookup |
| [ADR-0325](ADR-0325-bounded-iso-bmff-movie-codec-packet-event-queue-dispatch-invocation-intent.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Dispatch Invocation Intent |
| [ADR-0326](ADR-0326-caller-explicit-iso-bmff-movie-codec-packet-event-queue-dispatch-invocation-admission.md) | Caller-Explicit ISO BMFF Movie Codec Packet Event Queue Dispatch Invocation Admission |
| [ADR-0327](ADR-0327-bounded-iso-bmff-movie-codec-packet-event-queue-dispatch-admitted-invocation-selection.md) | Bounded ISO BMFF Movie Codec Packet Event Queue Dispatch Admitted Invocation Selection |
| [ADR-0328](ADR-0328-caller-bounded-iso-bmff-implicit-sbr-sync-extension-search.md) | Caller-Bounded ISO BMFF Implicit SBR Sync Extension Search |
| [ADR-0329](ADR-0329-caller-explicit-iso-bmff-implicit-sbr-sync-extension-resolution-policy.md) | Caller-Explicit ISO BMFF Implicit SBR Sync Extension Resolution Policy |
| [ADR-0330](ADR-0330-bounded-iso-bmff-track-codec-packet-sequence.md) | Bounded ISO BMFF Track Codec Packet Sequence |
| [ADR-0331](ADR-0331-bounded-iso-bmff-track-codec-packet-sequence-cursor.md) | Bounded ISO BMFF Track Codec Packet Sequence Cursor |
| [ADR-0332](ADR-0332-exact-iso-bmff-track-codec-packet-sequence-acknowledgement.md) | Exact ISO BMFF Track Codec Packet Sequence Acknowledgement |
| [ADR-0333](ADR-0333-bounded-iso-bmff-movie-track-codec-packet-sequence-set.md) | Bounded ISO BMFF Movie Track Codec Packet Sequence Set |
| [ADR-0334](ADR-0334-explicit-iso-bmff-movie-track-codec-packet-sequence-selection.md) | Explicit ISO BMFF Movie Track Codec Packet Sequence Selection |
| [ADR-0335](ADR-0335-bounded-iso-bmff-selected-track-codec-packet-sequence-cursor-set.md) | Bounded ISO BMFF Selected Track Codec Packet Sequence Cursor Set |
| [ADR-0336](ADR-0336-exact-iso-bmff-selected-sequence-packet-head-snapshot.md) | Exact ISO BMFF Selected Sequence Packet Head Snapshot |
| [ADR-0337](ADR-0337-exact-iso-bmff-selected-sequence-head-movie-time-comparison.md) | Exact ISO BMFF Selected Sequence Head Movie-Time Comparison |
| [ADR-0338](ADR-0338-caller-explicit-iso-bmff-sequence-advance-role-selection.md) | Caller-Explicit ISO BMFF Sequence Advance-Role Selection |
| [ADR-0339](ADR-0339-exact-iso-bmff-selected-sequence-cursor-set-advance.md) | Exact ISO BMFF Selected Sequence Cursor-Set Advance |
| [ADR-0340](ADR-0340-exact-iso-bmff-cross-track-sequence-merge-step.md) | Exact ISO BMFF Cross-Track Sequence Merge Step |
| [ADR-0341](ADR-0341-bounded-iso-bmff-cross-track-merge-step-sequence.md) | Bounded ISO BMFF Cross-Track Merge-Step Sequence |
| [ADR-0342](ADR-0342-caller-bounded-iso-bmff-cross-track-merge-traversal.md) | Caller-Bounded ISO BMFF Cross-Track Merge Traversal |
| [ADR-0343](ADR-0343-exact-iso-bmff-merge-traversal-continuation.md) | Exact ISO BMFF Merge Traversal Continuation |
| [ADR-0344](ADR-0344-exact-iso-bmff-packet-merge-completion.md) | Exact ISO BMFF Packet Merge Completion |
| [ADR-0345](ADR-0345-exact-iso-bmff-completed-merge-step-view.md) | Exact ISO BMFF Completed Merge-Step View |
| [ADR-0346](ADR-0346-bounded-iso-bmff-completed-merge-event-projection.md) | Bounded ISO BMFF Completed Merge-Event Projection |
| [ADR-0347](ADR-0347-bounded-iso-bmff-completed-merge-event-cursor.md) | Bounded ISO BMFF Completed Merge-Event Cursor |
| [ADR-0348](ADR-0348-exact-iso-bmff-completed-merge-event-acknowledgement.md) | Exact ISO BMFF Completed Merge-Event Acknowledgement |
| [ADR-0349](ADR-0349-caller-bounded-iso-bmff-completed-merge-event-traversal.md) | Caller-Bounded ISO BMFF Completed Merge-Event Traversal |
| [ADR-0350](ADR-0350-exact-iso-bmff-completed-merge-event-traversal-continuation.md) | Exact ISO BMFF Completed Merge-Event Traversal Continuation |
| [ADR-0351](ADR-0351-exact-iso-bmff-completed-merge-event-traversal-completion.md) | Exact ISO BMFF Completed Merge-Event Traversal Completion |
| [ADR-0352](ADR-0352-exact-iso-bmff-completed-merge-event-traversal-acknowledgement-view.md) | Exact ISO BMFF Completed Merge-Event Traversal Acknowledgement View |
| [ADR-0353](ADR-0353-exact-iso-bmff-completed-merge-event-traversal-time.md) | Exact ISO BMFF Completed Merge-Event Traversal Time |
| [ADR-0354](ADR-0354-caller-explicit-iso-bmff-completed-merge-event-traversal-clock-time.md) | Caller-Explicit ISO BMFF Completed Merge-Event Traversal Clock Time |
| [ADR-0355](ADR-0355-caller-explicit-iso-bmff-completed-merge-event-traversal-integral-clock-time.md) | Caller-Explicit ISO BMFF Completed Merge-Event Traversal Integral Clock Time |
| [ADR-0356](ADR-0356-caller-explicit-iso-bmff-completed-merge-event-traversal-clock-origin.md) | Caller-Explicit ISO BMFF Completed Merge-Event Traversal Clock Origin |
| [ADR-0357](ADR-0357-bounded-iso-bmff-completed-merge-event-traversal-deadline.md) | Bounded ISO BMFF Completed Merge-Event Traversal Deadline |
| [ADR-0358](ADR-0358-caller-explicit-iso-bmff-completed-merge-event-traversal-deadline-observation.md) | Caller-Explicit ISO BMFF Completed Merge-Event Traversal Deadline Observation |
| [ADR-0359](ADR-0359-caller-explicit-iso-bmff-completed-merge-event-traversal-dispatch-eligibility.md) | Caller-Explicit ISO BMFF Completed Merge-Event Traversal Dispatch Eligibility |
| [ADR-0360](ADR-0360-bounded-iso-bmff-completed-merge-event-traversal-dispatch-candidate-selection.md) | Bounded ISO BMFF Completed Merge-Event Traversal Dispatch Candidate Selection |
| [ADR-0361](ADR-0361-explicit-iso-bmff-completed-merge-event-traversal-dispatch-target-set.md) | Explicit ISO BMFF Completed Merge-Event Traversal Dispatch Target Set |
| [ADR-0362](ADR-0362-exact-iso-bmff-completed-merge-event-traversal-dispatch-target-binding.md) | Exact ISO BMFF Completed Merge-Event Traversal Dispatch Target Binding |
| [ADR-0363](ADR-0363-bounded-iso-bmff-completed-merge-event-traversal-dispatch-request.md) | Bounded ISO BMFF Completed Merge-Event Traversal Dispatch Request |
| [ADR-0364](ADR-0364-explicit-iso-bmff-completed-merge-event-traversal-dispatch-target-capability-set.md) | Explicit ISO BMFF Completed Merge-Event Traversal Dispatch Target Capability Set |
| [ADR-0365](ADR-0365-exact-iso-bmff-completed-merge-event-traversal-dispatch-target-resolution.md) | Exact ISO BMFF Completed Merge-Event Traversal Dispatch Target Resolution |
| [ADR-0366](ADR-0366-explicit-iso-bmff-completed-merge-event-traversal-dispatch-runtime-target-registry.md) | Explicit ISO BMFF Completed Merge-Event Traversal Dispatch Runtime Target Registry |
| [ADR-0367](ADR-0367-exact-iso-bmff-completed-merge-event-traversal-dispatch-runtime-target-lookup.md) | Exact ISO BMFF Completed Merge-Event Traversal Dispatch Runtime Target Lookup |
| [ADR-0368](ADR-0368-caller-identified-iso-bmff-completed-merge-event-traversal-dispatch-invocation-intent.md) | Caller-Identified ISO BMFF Completed Merge-Event Traversal Dispatch Invocation Intent |
| [ADR-0369](ADR-0369-caller-explicit-iso-bmff-completed-merge-event-traversal-dispatch-invocation-admission.md) | Caller-Explicit ISO BMFF Completed Merge-Event Traversal Dispatch Invocation Admission |
| [ADR-0370](ADR-0370-bounded-iso-bmff-completed-merge-event-traversal-dispatch-admitted-invocation-selection.md) | Bounded ISO BMFF Completed Merge-Event Traversal Dispatch Admitted Invocation Selection |
| [ADR-0371](ADR-0371-caller-bounded-iso-bmff-track-sample-sequence-plan.md) | Caller-Bounded ISO BMFF Track Sample Sequence Plan |
| [ADR-0372](ADR-0372-exact-iso-bmff-track-sample-edit-admission-projection.md) | Exact ISO BMFF Track Sample Edit-Admission Projection |
| [ADR-0373](ADR-0373-bounded-iso-bmff-track-admitted-sample-selection.md) | Bounded ISO BMFF Track Admitted Sample Selection |
| [ADR-0374](ADR-0374-exact-iso-bmff-track-admitted-sample-byte-range-projection.md) | Exact ISO BMFF Track Admitted Sample Byte-Range Projection |
| [ADR-0375](ADR-0375-exact-iso-bmff-track-admitted-sample-media-data-projection.md) | Exact ISO BMFF Track Admitted Sample Media-Data Projection |
| [ADR-0376](ADR-0376-bounded-iso-bmff-track-owned-sample-payload-projection.md) | Bounded ISO BMFF Track Owned Sample-Payload Projection |
| [ADR-0377](ADR-0377-exact-iso-bmff-track-edited-sample-packet-candidate-projection.md) | Exact ISO BMFF Track Edited-Sample Packet-Candidate Projection |
| [ADR-0378](ADR-0378-exact-iso-bmff-track-sample-description-selection-projection.md) | Exact ISO BMFF Track Sample-Description Selection Projection |
| [ADR-0379](ADR-0379-exact-iso-bmff-track-sample-entry-parse-projection.md) | Exact ISO BMFF Track Sample-Entry Parse Projection |
| [ADR-0380](ADR-0380-exact-iso-bmff-track-codec-configuration-projection.md) | Exact ISO BMFF Track Codec-Configuration Projection |
| [ADR-0381](ADR-0381-bounded-iso-bmff-track-codec-packet-composition-projection.md) | Bounded ISO BMFF Track Codec-Packet Composition Projection |
| [ADR-0382](ADR-0382-exact-iso-bmff-track-codec-packet-binding-projection.md) | Exact ISO BMFF Track Codec-Packet Binding Projection |
| [ADR-0383](ADR-0383-exact-iso-bmff-movie-track-codec-packet-binding-projection.md) | Exact ISO BMFF Movie-Track Codec-Packet Binding Projection |
| [ADR-0384](ADR-0384-exact-iso-bmff-movie-track-codec-packet-sequence-projection.md) | Exact ISO BMFF Movie-Track Codec-Packet Sequence Projection |
| [ADR-0385](ADR-0385-exact-iso-bmff-movie-track-codec-packet-sequence-set-projection.md) | Exact ISO BMFF Movie-Track Codec-Packet Sequence-Set Projection |
| [ADR-0386](ADR-0386-caller-explicit-iso-bmff-movie-track-codec-packet-sequence-selection-projection.md) | Caller-Explicit ISO BMFF Movie-Track Codec-Packet Sequence Selection Projection |
| [ADR-0387](ADR-0387-exact-iso-bmff-selected-sequence-initial-cursor-set-projection.md) | Exact ISO BMFF Selected-Sequence Initial Cursor-Set Projection |
| [ADR-0388](ADR-0388-caller-bounded-iso-bmff-projected-sequence-merge-traversal.md) | Caller-Bounded ISO BMFF Projected-Sequence Merge Traversal |
| [ADR-0389](ADR-0389-exact-iso-bmff-projected-sequence-merge-continuation.md) | Exact ISO BMFF Projected-Sequence Merge Continuation |
| [ADR-0390](ADR-0390-exact-iso-bmff-projected-sequence-merge-completion.md) | Exact ISO BMFF Projected-Sequence Merge Completion |
| [ADR-0391](ADR-0391-exact-iso-bmff-projected-completed-merge-step-view.md) | Exact ISO BMFF Projected Completed Merge-Step View |
| [ADR-0392](ADR-0392-bounded-iso-bmff-projected-completed-merge-events.md) | Bounded ISO BMFF Projected Completed Merge Events |
| [ADR-0393](ADR-0393-exact-iso-bmff-projected-completed-event-initial-cursor.md) | Exact ISO BMFF Projected Completed-Event Initial Cursor |
| [ADR-0394](ADR-0394-caller-bounded-iso-bmff-projected-completed-event-traversal.md) | Caller-Bounded ISO BMFF Projected Completed-Event Traversal |
| [ADR-0395](ADR-0395-exact-iso-bmff-projected-completed-event-traversal-continuation.md) | Exact ISO BMFF Projected Completed-Event Traversal Continuation |
| [ADR-0396](ADR-0396-exact-iso-bmff-projected-completed-event-traversal-completion.md) | Exact ISO BMFF Projected Completed-Event Traversal Completion |
| [ADR-0397](ADR-0397-exact-iso-bmff-projected-completed-event-acknowledgement-view.md) | Exact ISO BMFF Projected Completed-Event Acknowledgement View |
| [ADR-0398](ADR-0398-exact-iso-bmff-projected-completed-event-traversal-time.md) | Exact ISO BMFF Projected Completed-Event Traversal Time |
| [ADR-0399](ADR-0399-caller-explicit-iso-bmff-projected-completed-event-traversal-clock-time.md) | Caller-Explicit ISO BMFF Projected Completed-Event Traversal Clock Time |
| [ADR-0400](ADR-0400-caller-explicit-iso-bmff-projected-completed-event-traversal-integral-clock-time.md) | Caller-Explicit ISO BMFF Projected Completed-Event Traversal Integral Clock Time |
| [ADR-0401](ADR-0401-caller-explicit-iso-bmff-projected-completed-event-traversal-clock-origin.md) | Caller-Explicit ISO BMFF Projected Completed-Event Traversal Clock Origin |
| [ADR-0402](ADR-0402-bounded-iso-bmff-projected-completed-event-traversal-deadline.md) | Bounded ISO BMFF Projected Completed-Event Traversal Deadline |
| [ADR-0403](ADR-0403-caller-explicit-iso-bmff-projected-completed-event-traversal-deadline-observation.md) | Caller-Explicit ISO BMFF Projected Completed-Event Traversal Deadline Observation |
| [ADR-0404](ADR-0404-caller-explicit-iso-bmff-projected-completed-event-traversal-dispatch-eligibility.md) | Caller-Explicit ISO BMFF Projected Completed-Event Traversal Dispatch Eligibility |
| [ADR-0405](ADR-0405-caller-bounded-iso-bmff-projected-completed-event-traversal-dispatch-candidate-selection.md) | Caller-Bounded ISO BMFF Projected Completed-Event Traversal Dispatch Candidate Selection |
| [ADR-0406](ADR-0406-explicit-iso-bmff-projected-completed-event-traversal-dispatch-target-set.md) | Explicit ISO BMFF Projected Completed-Event Traversal Dispatch Target Set |
| [ADR-0407](ADR-0407-exact-iso-bmff-projected-completed-event-traversal-dispatch-target-binding.md) | Exact ISO BMFF Projected Completed-Event Traversal Dispatch Target Binding |
| [ADR-0408](ADR-0408-bounded-iso-bmff-projected-completed-event-traversal-dispatch-request.md) | Bounded ISO BMFF Projected Completed-Event Traversal Dispatch Request |
| [ADR-0409](ADR-0409-explicit-iso-bmff-projected-completed-event-traversal-dispatch-target-capability-set.md) | Explicit ISO BMFF Projected Completed-Event Traversal Dispatch Target Capability Set |
| [ADR-0410](ADR-0410-exact-iso-bmff-projected-completed-event-traversal-dispatch-target-resolution.md) | Exact ISO BMFF Projected Completed-Event Traversal Dispatch Target Resolution |
| [ADR-0411](ADR-0411-explicit-iso-bmff-projected-completed-event-traversal-dispatch-runtime-target-registry.md) | Explicit ISO BMFF Projected Completed-Event Traversal Dispatch Runtime-Target Registry |
| [ADR-0412](ADR-0412-exact-iso-bmff-projected-completed-event-traversal-dispatch-runtime-target-lookup.md) | Exact ISO BMFF Projected Completed-Event Traversal Dispatch Runtime-Target Lookup |
| [ADR-0413](ADR-0413-caller-identified-iso-bmff-projected-completed-event-traversal-dispatch-invocation-intent.md) | Caller-Identified ISO BMFF Projected Completed-Event Traversal Dispatch Invocation Intent |
| [ADR-0414](ADR-0414-caller-explicit-iso-bmff-projected-completed-event-traversal-dispatch-invocation-admission.md) | Caller-Explicit ISO BMFF Projected Completed-Event Traversal Dispatch Invocation Admission |
| [ADR-0415](ADR-0415-caller-bounded-iso-bmff-projected-completed-event-traversal-dispatch-admitted-invocation-selection.md) | Caller-Bounded ISO BMFF Projected Completed-Event Traversal Dispatch Admitted-Invocation Selection |
| [ADR-0416](ADR-0416-bounded-iso-bmff-track-extends-box.md) | Bounded ISO BMFF Track Extends Box |
| [ADR-0417](ADR-0417-bounded-iso-bmff-movie-fragment-header.md) | Bounded ISO BMFF Movie Fragment Header |
| [ADR-0418](ADR-0418-bounded-iso-bmff-track-fragment-header.md) | Bounded ISO BMFF Track Fragment Header |
| [ADR-0419](ADR-0419-bounded-iso-bmff-track-fragment-decode-time.md) | Bounded ISO BMFF Track Fragment Decode Time |
| [ADR-0420](ADR-0420-bounded-iso-bmff-track-run.md) | Bounded ISO BMFF Track Run |
| [ADR-0421](ADR-0421-bounded-iso-bmff-fragment-sample-default-resolution.md) | Bounded ISO BMFF Fragment Sample Default Resolution |
| [ADR-0422](ADR-0422-bounded-iso-bmff-fragment-sample-timing-projection.md) | Bounded ISO BMFF Fragment Sample Timing Projection |
| [ADR-0423](ADR-0423-bounded-iso-bmff-fragment-run-data-origin-resolution.md) | Bounded ISO BMFF Fragment Run Data Origin Resolution |
| [ADR-0424](ADR-0424-bounded-iso-bmff-fragment-sample-byte-range-projection.md) | Bounded ISO BMFF Fragment Sample Byte-Range Projection |
| [ADR-0425](ADR-0425-bounded-iso-bmff-fragment-sample-metadata-projection.md) | Bounded ISO BMFF Fragment Sample Metadata Projection |
| [ADR-0426](ADR-0426-bounded-iso-bmff-fragment-sample-rational-time-projection.md) | Bounded ISO BMFF Fragment Sample Rational-Time Projection |
| [ADR-0427](ADR-0427-bounded-iso-bmff-fragment-sample-presentation-order.md) | Bounded ISO BMFF Fragment Sample Presentation Order |
| [ADR-0428](ADR-0428-bounded-iso-bmff-movie-fragment-sequence-continuity.md) | Bounded ISO BMFF Movie Fragment Sequence Continuity |
| [ADR-0429](ADR-0429-bounded-iso-bmff-track-fragment-decode-continuity.md) | Bounded ISO BMFF Track Fragment Decode Continuity |
| [ADR-0430](ADR-0430-bounded-iso-bmff-fragment-continuity-binding.md) | Bounded ISO BMFF Fragment Continuity Binding |
| [ADR-0431](ADR-0431-bounded-iso-bmff-fragment-continuity-chain.md) | Bounded ISO BMFF Fragment Continuity Chain |
| [ADR-0432](ADR-0432-bounded-iso-bmff-fragment-continuity-summary.md) | Bounded ISO BMFF Fragment Continuity Summary |
| [ADR-0433](ADR-0433-bounded-iso-bmff-fragment-sample-batch.md) | Bounded ISO BMFF Fragment Sample Batch |
| [ADR-0434](ADR-0434-bounded-iso-bmff-fragment-sample-batch-chain.md) | Bounded ISO BMFF Fragment Sample Batch Chain |
| [ADR-0435](ADR-0435-bounded-iso-bmff-fragment-sample-batch-presentation-merge.md) | Bounded ISO BMFF Fragment Sample Batch Presentation Merge |
| [ADR-0436](ADR-0436-bounded-iso-bmff-fragment-sample-merge-cursor.md) | Bounded ISO BMFF Fragment Sample Merge Cursor |
| [ADR-0437](ADR-0437-exact-iso-bmff-fragment-sample-merge-cursor-step.md) | Exact ISO BMFF Fragment Sample Merge Cursor Step |
| [ADR-0438](ADR-0438-bounded-iso-bmff-fragment-sample-merge-traversal.md) | Bounded ISO BMFF Fragment Sample Merge Traversal |
| [ADR-0439](ADR-0439-exact-iso-bmff-fragment-sample-merge-traversal-completion.md) | Exact ISO BMFF Fragment Sample Merge Traversal Completion |
| [ADR-0440](ADR-0440-bounded-iso-bmff-fragment-sample-merge-traversal-acknowledgement-view.md) | Bounded ISO BMFF Fragment Sample Merge Traversal Acknowledgement View |
| [ADR-0441](ADR-0441-exact-iso-bmff-fragment-sample-merge-traversal-acknowledgement-view-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Acknowledgement View Source Projection |
| [ADR-0442](ADR-0442-exact-iso-bmff-fragment-sample-merge-traversal-time-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Time Projection |
| [ADR-0443](ADR-0443-exact-iso-bmff-fragment-sample-merge-traversal-time-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Time Source Projection |
| [ADR-0444](ADR-0444-caller-explicit-iso-bmff-fragment-sample-merge-traversal-integral-time-projection.md) | Caller-Explicit ISO BMFF Fragment Sample Merge Traversal Integral Time Projection |
| [ADR-0445](ADR-0445-exact-iso-bmff-fragment-sample-merge-traversal-integral-time-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Integral Time Source Projection |
| [ADR-0446](ADR-0446-caller-explicit-iso-bmff-fragment-sample-merge-traversal-clock-origin-projection.md) | Caller-Explicit ISO BMFF Fragment Sample Merge Traversal Clock Origin Projection |
| [ADR-0447](ADR-0447-exact-iso-bmff-fragment-sample-merge-traversal-clock-origin-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Clock Origin Source Projection |
| [ADR-0448](ADR-0448-bounded-iso-bmff-fragment-sample-merge-traversal-deadline-projection.md) | Bounded ISO BMFF Fragment Sample Merge Traversal Deadline Projection |
| [ADR-0449](ADR-0449-exact-iso-bmff-fragment-sample-merge-traversal-deadline-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Deadline Source Projection |
| [ADR-0450](ADR-0450-caller-explicit-iso-bmff-fragment-sample-merge-traversal-deadline-observation.md) | Caller-Explicit ISO BMFF Fragment Sample Merge Traversal Deadline Observation |
| [ADR-0451](ADR-0451-exact-iso-bmff-fragment-sample-merge-traversal-deadline-observation-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Deadline Observation Source Projection |
| [ADR-0452](ADR-0452-caller-explicit-iso-bmff-fragment-sample-merge-traversal-deadline-eligibility.md) | Caller-Explicit ISO BMFF Fragment Sample Merge Traversal Deadline Eligibility |
| [ADR-0453](ADR-0453-exact-iso-bmff-fragment-sample-merge-traversal-deadline-eligibility-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Deadline Eligibility Source Projection |
| [ADR-0454](ADR-0454-caller-bounded-iso-bmff-fragment-sample-merge-traversal-eligible-selection.md) | Caller-Bounded ISO BMFF Fragment Sample Merge Traversal Eligible Selection |
| [ADR-0455](ADR-0455-exact-iso-bmff-fragment-sample-merge-traversal-eligible-selection-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Eligible Selection Source Projection |
| [ADR-0456](ADR-0456-exact-iso-bmff-fragment-sample-merge-traversal-request-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Request Projection |
| [ADR-0457](ADR-0457-exact-iso-bmff-fragment-sample-merge-traversal-request-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Request Source Projection |
| [ADR-0458](ADR-0458-caller-explicit-iso-bmff-fragment-sample-merge-traversal-consumer-identity.md) | Caller-Explicit ISO BMFF Fragment Sample Merge Traversal Consumer Identity |
| [ADR-0459](ADR-0459-exact-iso-bmff-fragment-sample-merge-traversal-consumer-binding.md) | Exact ISO BMFF Fragment Sample Merge Traversal Consumer Binding |
| [ADR-0460](ADR-0460-caller-explicit-iso-bmff-fragment-sample-merge-traversal-consumer-batch-identity.md) | Caller-Explicit ISO BMFF Fragment Sample Merge Traversal Consumer Batch Identity |
| [ADR-0461](ADR-0461-bounded-iso-bmff-fragment-sample-merge-traversal-consumer-batch-projection.md) | Bounded ISO BMFF Fragment Sample Merge Traversal Consumer Batch Projection |
| [ADR-0462](ADR-0462-bounded-iso-bmff-fragment-sample-merge-traversal-submission-intent-projection.md) | Bounded ISO BMFF Fragment Sample Merge Traversal Submission Intent Projection |
| [ADR-0463](ADR-0463-caller-explicit-iso-bmff-fragment-sample-merge-traversal-submission-classification.md) | Caller-Explicit ISO BMFF Fragment Sample Merge Traversal Submission Classification |
| [ADR-0464](ADR-0464-caller-bounded-iso-bmff-fragment-sample-merge-traversal-submission-selection.md) | Caller-Bounded ISO BMFF Fragment Sample Merge Traversal Submission Selection |
| [ADR-0465](ADR-0465-exact-iso-bmff-fragment-sample-merge-traversal-submission-manifest-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Submission Manifest Projection |
| [ADR-0466](ADR-0466-exact-iso-bmff-fragment-sample-merge-traversal-submission-manifest-source-projection.md) | Exact ISO BMFF Fragment Sample Merge Traversal Submission Manifest Source Projection |
| [ADR-0467](ADR-0467-declarative-iso-bmff-fragment-sample-merge-traversal-submission-manifest-summary.md) | Declarative ISO BMFF Fragment Sample Merge Traversal Submission Manifest Summary |
| [ADR-0468](ADR-0468-bounded-iso-bmff-fragment-sample-merge-traversal-submission-manifest-segments.md) | Bounded ISO BMFF Fragment Sample Merge Traversal Submission Manifest Segments |
| [ADR-0469](ADR-0469-bounded-iso-bmff-fragment-sample-merge-traversal-submission-manifest-segment-cursor.md) | Bounded ISO BMFF Fragment Sample Merge Traversal Submission Manifest Segment Cursor |
| [ADR-0470](ADR-0470-exact-iso-bmff-fragment-sample-merge-traversal-submission-manifest-segment-cursor-step.md) | Exact ISO BMFF Fragment Sample Merge Traversal Submission Manifest Segment Cursor Step |
| [ADR-0471](ADR-0471-bounded-iso-bmff-fragment-sample-merge-traversal-submission-manifest-segment-traversal.md) | Bounded ISO BMFF Fragment Sample Merge Traversal Submission Manifest Segment Traversal |
| [ADR-0472](ADR-0472-exact-iso-bmff-fragment-sample-merge-traversal-submission-manifest-segment-completion.md) | Exact ISO BMFF Fragment Sample Merge Traversal Submission Manifest Segment Completion |
| [ADR-0473](ADR-0473-exact-iso-bmff-fragment-sample-merge-traversal-submission-manifest-completed-segment-view.md) | Exact ISO BMFF Fragment Sample Merge Traversal Submission Manifest Completed Segment View |
| [ADR-0474](ADR-0474-bounded-iso-bmff-regular-track-demux-composition.md) | Bounded ISO BMFF Regular Track Demux Composition |
| [ADR-0475](ADR-0475-bounded-iso-bmff-regular-movie-demux-composition.md) | Bounded ISO BMFF Regular Movie Demux Composition |
| [ADR-0476](ADR-0476-selected-iso-bmff-regular-movie-managed-decoder-preparation.md) | Selected ISO BMFF Regular Movie Managed Decoder Preparation |
| [ADR-0477](ADR-0477-bounded-iso-bmff-avc-managed-decoder-preparation.md) | Bounded ISO BMFF AVC Managed Decoder Preparation |
| [ADR-0478](ADR-0478-exact-iso-bmff-regular-movie-verified-runtime-capability-binding.md) | Exact ISO BMFF Regular Movie Verified Runtime Capability Binding |
| [ADR-0479](ADR-0479-bounded-iso-bmff-regular-movie-native-decoder-session.md) | Bounded ISO BMFF Regular Movie Native Decoder Session |
| [ADR-0480](ADR-0480-bounded-iso-bmff-regular-movie-native-packet-submission.md) | Bounded ISO BMFF Regular Movie Native Packet Submission |
| [ADR-0481](ADR-0481-bounded-iso-bmff-regular-movie-native-decode-progress.md) | Bounded ISO BMFF Regular Movie Native Decode Progress |
| [ADR-0482](ADR-0482-exact-iso-bmff-regular-movie-scheduler-ingress.md) | Exact ISO BMFF Regular Movie Scheduler Ingress |
| [ADR-0483](ADR-0483-exact-iso-bmff-regular-movie-scheduler-canonical-sink-delivery.md) | Exact ISO BMFF Regular Movie Scheduler Canonical Sink Delivery |
| [ADR-0484](ADR-0484-exact-iso-bmff-regular-movie-windows-output-sink-adaptation.md) | Exact ISO BMFF Regular Movie Windows Output Sink Adaptation |
| [ADR-0485](ADR-0485-caller-timed-iso-bmff-regular-movie-scheduler-delivery-admission.md) | Caller-Timed ISO BMFF Regular Movie Scheduler Delivery Admission |
| [ADR-0486](ADR-0486-bounded-iso-bmff-regular-movie-timed-delivery-wait-driver.md) | Bounded ISO BMFF Regular Movie Timed Delivery Wait Driver |
| [ADR-0487](ADR-0487-bounded-iso-bmff-regular-movie-windows-output-reconfiguration.md) | Bounded ISO BMFF Regular Movie Windows Output Reconfiguration |
| [ADR-0488](ADR-0488-coordinated-iso-bmff-regular-movie-timed-delivery-reset.md) | Coordinated ISO BMFF Regular Movie Timed Delivery Reset |
| [ADR-0489](ADR-0489-bounded-iso-bmff-regular-movie-native-decoder-discontinuity-reset.md) | Bounded ISO BMFF Regular Movie Native Decoder Discontinuity Reset |
| [ADR-0490](ADR-0490-shared-manual-and-automatic-recording-runtime.md) | Shared Manual and Automatic Recording Runtime |
| [ADR-0491](ADR-0491-loopback-OBS-RTMP-FLV-ingest-foundation.md) | Loopback OBS RTMP FLV Ingest Foundation |
| [ADR-0492](ADR-0492-typed-pcp-quit-compatibility-without-identity-migration.md) | Typed PCP QUIT Compatibility Without Identity Migration |
| [ADR-0493](ADR-0493-owner-scoped-pcp-host-directory-and-referrals.md) | Owner Scoped PCP HOST Directory and Referrals |
| [ADR-0494](ADR-0494-opt-in-smart-relay-recovery.md) | Opt In Smart Relay Recovery |
| [ADR-0495](ADR-0495-shared-public-smart-relay-owner-and-nat-integration.md) | Shared public Smart Relay Owner and NAT integration |
| [ADR-0496](ADR-0496-pecarecorder-settings-importer.md) | PeCaRecorder 設定インポーター（Core / UI 分離およびバイナリ解析仕様） |
