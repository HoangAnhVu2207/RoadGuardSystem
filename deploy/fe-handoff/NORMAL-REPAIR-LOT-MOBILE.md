# NORMAL repair lot – Mobile handoff

Status: CURRENT_VERIFIED backend contract. Mobile changes are limited to consuming existing task and group screens. No new lot-approval UI is required for Crew.

## Crew contract

The PM dispatch endpoint creates one existing NORMAL field task per approved lot member. Crew continues to use the current task list/detail and existing accept, start, submission, supplement and review flow.

Read:
- GET /api/v1/me/inspection-tasks?mode=NORMAL
- GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}
- Existing task submission and review endpoints already used by Mobile.
- GET /api/v1/projects/{projectId}/normal-dispatch-groups/{groupId}/dispatches/{intentId} for PM/SUP progress only. Crew sees only assigned members.

Render task id, route, scope, measurement type, dueAt and instructions. Keep the full UUID for API calls. Do not derive a new lot or task identity from display text.

## Guarantees

The backend pins project, defect, field task, route version, segment set, location frame, source hash, approved plan and checklist before dispatch. A point-measurement source is accepted only through the R2 referral/version/hash checks. A FIELD source remains READY + CONFIRM. No task is created by approval until the supervisor transaction succeeds.

## Retry and states

Treat COMMITTED as the dispatch receipt. On a network timeout, refresh the task list and task detail before retrying. Crew must not retry PM dispatch. Keep existing offline V1–V4 signed/replay/evidence behavior. A submitted result can be SUPPLEMENT_REQUIRED. Retain prior evidence and submit the supplement with the existing task contract. Do not mark a task complete from local time alone.

## Non-goals

Do not add a separate lot task type, bypass permissions, accept a stale source, change signed URLs, or expose private storage. The Web owns preview, submit, approve and dispatch. Mobile only consumes the resulting NORMAL tasks.
