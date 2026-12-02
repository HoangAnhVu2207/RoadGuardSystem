# Mobile — Reporter OTP registration expiry and recovery

Owner2026-12-02 confirmed Pending recovery. Source delivery commit is pinned in final handoff; no deploy/Ubuntu rollout in this task. This is an additive success response plus specific error codes; generic input validation and existing authentication transport remain.

## API mapping

All anonymous JSON commands require `Idempotency-Key`; no Bearer/Web cookie or CSRF is required for these Mobile endpoints.

| API | POST path | Body | Success |
|---|---|---|---|
|010|`/api/v1/auth/reporter-registrations`|`{"email":"reporter@example.test","password":"<original password>","displayName":"Reporter","reporterType":"CITIZEN"}`|202 + intent response|
|011|`/api/v1/auth/reporter-registrations/resend`|`{"intentId":"<intent-id>"}`|202 + intent response|
|012|`/api/v1/auth/reporter-registrations/verify`|`{"intentId":"<intent-id>","otp":"<six digits>"}`|200 + existing token/user response|

Password follows current backend policy; do not change password/profile during expired Pending recovery. reporterType remains existing CITIZEN/INVESTOR_REPRESENTATIVE wire values. Location on202 is retained; do not assume it is a new GET discovery endpoint.

Example intent response (illustrative timestamp/ID):

```json
{
  "intentId":"63ea6e19-28ca-4325-a614-f85032e065ed",
  "status":"PENDING_VERIFICATION",
  "resendAfterSeconds":60,
  "expiresAt":"2026-12-02T10:10:00+00:00"
}
```

`expiresAt` is persisted UTC date-time of this exact OTP/intent generation. `resendAfterSeconds` is remaining resend cooldown, NOT OTP lifetime. Defaults: OTP/intent10minutes, cooldown60seconds,5wrong attempts,3resends per15-minute window; actual configuration may override these. At exactexpiresAt, OTP is expired.

## Errors: use code, never parse message

All failures use ProblemDetails + code/correlationId. Preserve correlation when reporting a problem, never password/OTP/token.

| HTTP | code | Mobile action |
|---|---|---|
|400|`validation_error`|Fix required/format/input fields; malformed OTP is not counted as wrong OTP|
|400|`registration_otp_invalid`|Valid-shaped code is wrong/invalid for the live generation; do not silently retry|
|404|`not_found`|Intent ID absent; restart registration with a new operation|
|409|`registration_intent_consumed`|Intent already used; do not verify/resend as a new command. Same committed verify key/body still replays successfully|
|410|`registration_otp_expired`|OTP AND intent expired: go back to registration using original email/password; resend does not revive it|
|429|`registration_otp_attempts_exceeded`|Wrong-attempt budget exhausted; do not auto-retry. Expired intent recovery still follows original credentials|
|429|`validation_error`|Resend/registration cooldown or resend-window limit; keep the draft and wait, do not rotate keys to bypass limits|
|409|`duplicate_request`|Same key reused for another body; reconcile original operation, use new key only for a new intention|
|409|`identity_email_conflict`|Persistence conflict; do not infer email existence from this generic concurrency outcome|
|503|`internal_error`|Mail delivery unavailable; intent may already be committed; do not assume no write happened|

Order: input validation → matching committed receipt/replay or key conflict → missing intent → consumed → expired → attempt/cooldown/rate → OTP. Thus consumed+expired returns409consumed for a NEW key; retry of the successful verify operation returns200 without another session.

## Before expiry and recovery after expiry

Before expiry: enable resend only after cooldown; successful resend invalidates old code, resets attempt count and returns the newly committed expiry. Rate limits still apply. Do not submit the previous generation's code.

After expiry: **registration again**, original email and password. Backend only reuses an unverified ReporterPending with matching original PasswordHasher proof and unchanged current account state. Password/profile/ReporterType remain stored originals even if repeat body changes them. New intent is linked to the same user; old activation links are invalidated. Concurrent repeat requests cannot produce multiple live activation paths. New-key requests during cooldown get429; matching replay returns the committed intent without another email.

For active email, another role, or wrong original password, response remains opaque; it does not disclose account existence, activate the account or issue login tokens. Do not show “email exists” based on an opaque accepted response. If the original password is unknown, this flow does not reset it; a separate approved recovery decision is needed.

## Retry and countdown

Persist original request/key before sending. Timeout retry uses SAME key and SAME body. Do not register/resend again with a fresh key merely because the response was lost. After resend success replace local intent-expiry with returnedexpiresAt. Replay of an older generation can return that older committedexpiry and does not re-enable its old code; ignore an out-of-order response if the app already holds a newer generation. An OTP generation number is not added to the public response in this change.

New receipts snapshot expiry/generation; historical receipts without snapshot use current stored intent expiry (never recomputed from now). Backend cannot reconstruct an overwritten historical generation's exact expiry; no fake backfill or receipt rewrite.

Use parsed UTCexpiresAt for countdown, recompute on foreground against current clock, and handle local clock skew/network delay. Client warning is advisory; backend clock/state decides validity and returns410 at/after expiry. Do not auto-resend/register on app foreground. OTP expiry is independent of resend cooldown; do not derive lifetime from resendAfterSeconds.

## Verification and deployment boundary

Local controlled-clock HTTP/SQL and mail-sink results are recorded in final delivery/spec. No actual SMTP/Mobile/Ubuntu check in this task, no new migration. Deploy branch/runtime unchanged until separately authorized. FE integration requires backend serving the delivered commit; source push alone does not update runtime.
