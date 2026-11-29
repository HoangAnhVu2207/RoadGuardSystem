# Report Possible Matches Design

**Status** · `TARGET_CONFIRMED` for Task B. The owner approved implementation and local verification on 29/11/2026.

## Intent

Allow a Project Manager to find reports that may describe the same incident, using server-owned GPS, accuracy, and submitted time. The BE returns candidates and records explicit PM decisions through the existing Case and Candidate decision flows.

## Current verified capabilities

- Report-to-defect candidates already use `GET /api/v1/projects/{projectId}/candidates?sourceKind=REPORT&sourceId=...`.
- `POST /api/v1/projects/{projectId}/candidate-decisions` already supports `KEEP_NEW`, `LINK_EXISTING`, and `REJECT` with source and target versions plus idempotency.
- Case report grouping already uses `POST /api/v1/cases/{caseId}/report-links` with Case ETags, source Case versions, reason, and idempotency.
- The existing spatial repository measures WGS84 points with SQL Server `geography` in metres and measures points against project UTM geometry in metres.

## Report candidate search

Add a read-only endpoint.

```text
GET /api/v1/projects/{projectId}/reports/{reportId}/possible-matches?evidenceId={evidenceId}&limit={limit}&cursor={cursor}
```

The endpoint is PM-only and project-scoped. The server owns the initial search radius of 100 metres. The algorithm identifier is `report-match-v1`.

The selected evidence must belong to the source report. With valid source GPS, the server compares it with valid evidence GPS from active reports in the same project. Candidates satisfy `distanceMeters <= radiusMeters`, exclude the source report, and are ordered by distance, absolute submitted-time difference, and report ID. The response includes the source location status, candidate evidence, distance, time delta, accuracy, reason codes, algorithm version, radius, and cursor.

Missing source GPS returns HTTP 200 with an empty candidate list and `GPS_MISSING`. Missing accuracy stays `null` and adds `ACCURACY_UNAVAILABLE`. The endpoint never concludes that two reports are duplicates.

## Decision behavior

- Report-to-report grouping reuses Case report links. It preserves reports and link history and does not create a Defect, close a Case, create work, or publish a result.
- Report-to-defect review reuses the existing candidate endpoint and candidate decision endpoint.
- `LINK_EXISTING` records the source link and decision without changing the Defect lifecycle.
- `KEEP_NEW` and `REJECT` retain their existing behavior.
- A `LINK_EXISTING` request targeting a Defect whose existing repair projection is accepted must return `409 repaired_defect_requires_recurrence_review`. The first release does not auto-link a new report to a completed repair.

## Non-goals

- AI image similarity or automatic duplicate confirmation.
- Client-selected radius or client-calculated distance.
- Automatic Case grouping, Defect creation, task assignment, notification, or publication.
- New matching state machine or seed data.
- Schema migration unless implementation review proves an existing read model cannot support the query.

## Security and consistency

The endpoint returns `401` without a valid session and `403` for a PM outside the project. Writes retain project scope, source and target version checks, Case `If-Match` where applicable, and `Idempotency-Key`. Candidate reads are no-store and have no side effects.

## Confirmed decisions

1. Start with a server radius of 100 metres.
2. Block new REPORT `LINK_EXISTING` decisions for accepted repairs with the recurrence-review error.
