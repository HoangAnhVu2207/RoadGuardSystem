# Loopback CORS for test Web clients

Owner scope 2026-12-05. Base c7f5c72191075b90b11712d1c3649c79ba816dcb. Main checkout WIP untouched; codex/local-loopback-cors is separate. No production business/auth/schema change. No source rollout permitted in this task.

## Three independent layers

1. **FE dev server/proxy:** no FE checkout/config was provided or edited. Prefer same-origin HTTPS `/api/v1` proxy to the HTTPS BE. Preserve Cookie, Set-Cookie, X-CSRF-TOKEN, ETag/If-Match and Idempotency-Key; never cache private responses. Current session cookie stays Secure/HttpOnly/SameSite=Lax. Direct cross-site browser calls from localhost to Ubuntu can still be blocked by SameSite/third-party-cookie policy even when CORS succeeds. HTTP origins are CORS-admissible, not proof a Secure session cookie works on HTTP. Do not change SameSite or drop CSRF as a workaround.
2. **BE API:** Development registers `DevelopmentBrowser`; exact URL-parsed localhost/127.0.0.1 hosts on any port1–65535 plus explicit configured origins. Production `ServerDeployment` keeps its original explicit HTTPS allowlist by default. New `ServerDeployment:AllowLoopbackTestOrigins=true` opt-in adds the same parser-based loopback allowance. False disables it; no Development/Handoff environment switch needed. Credentials are allowed with the exact accepted origin, Vary:Origin, never wildcard. CSRF/authority/session validation/cookie settings unchanged.
3. **Storage:** MinIO is a separate origin/policy. Source-pinned provider07c3a429... uses wildcard.MatchSimple on full origin strings, not URL parsing of host/port. Bucket CORS read returned404 NoSuchCORSConfiguration; effective policy comes from MINIO_API_CORS_ALLOW_ORIGIN. `http://localhost:*` can match malformed/userinfo strings and is not the requested parser validation. No wildcard was installed. Do not edit signed URL host/port/path/query. No bucket public access or credential forwarding.

## API configuration

```json
{"ServerDeployment":{"AllowLoopbackTestOrigins":true}}
```

Merge the one key into existing configuration, preserve AllowedOrigins and private values. Requires this source to be released, not just edited JSON. Disable by false and approved API recreate in a later operations window. Development additional explicit Vercel entries can be supplied via `DevelopmentCors:AllowedOrigins`; existing Handoff/ServerDeployment lists and RG_FE_ORIGINS are preserved as explicit values. Unknown/malformed wildcard/path/userinfo origins are never dynamically reflected.

## Ubuntu observed/staged state (NOT rolled out)

Live active/current c7f5c72; API/AI/SQL/MinIO all healthy. API effective list only https://192.168.1.11:8443. There was no API Vercel entry to remove. Storage list: same LAN origin, https://localhost:8743, https://localhost:3000, https://roadguard-fe-drone-web.vercel.app; kept all unchanged.

Backed up `/etc/roadguard/application.json` and `/etc/roadguard/maintenance.json` into `/srv/roadguard/backups/20261205T065403Z-loopback-cors-config/`, root-only with byte hashes checked. Added only ServerDeployment.AllowLoopbackTestOrigins=true. **Staged configuration only: current binary does not read the new key; effective API behavior has NOT changed.** No restart/recreate/source rollout. No Funnel/port/volume/seed/DB change.

Live preflight after staging: API OPTIONS204 but no ACAO for both localhost ports,127.0.0.1,Vercel or spoofed host (new code not released). Storage permits existing localhost3000 and Vercel; not localhost6123 or127.0.0.1; spoofed localhost.evil.com gets no ACAO. HTTP204 alone is not CORS success. Public health200.

## Storage test solution and limit

Optional isolated-local overlay `compose.local-cors.yaml` puts the local gateway on the **same existing signed public port** and removes only MinIO's duplicate host port mapping in that local Compose project. Use after compose.yaml and any HTTPS overlay, with Compose supporting !reset. Gateway upstream is private HTTP MinIO in the isolated local network. It streams the raw request-target/body and preserves signed Host and upload headers, strips upstream CORS/Set-Cookie and API credentials, and owns one parsed-origin CORS response. PUT/GET/HEAD + OPTIONS, explicit upload/checksum/range headers, ETag exposure, no Allow-Credentials. Add existing explicit Vercel origins through RG_STORAGE_EXPLICIT_ORIGINS. No wildcard, no rewrite, no log of query signatures.

This overlay was NOT installed on Ubuntu. Ubuntu Funnel currently routes public443→API localhost8443 and public8443→MinIO localhost9443. Inserting a gateway there requires a separately reviewed route/upstream deployment; changing Funnel or port is forbidden by this task. Consequently automatic any-port **storage on Ubuntu remains NOT IMPLEMENTED/NOT EFFECTIVE**. Safe immediate alternative is FE same-origin API proxy plus existing approved fixed storage origin until that source/proxy release is agreed; do not claim proxying API fixes signed storage. The optional local gateway does not magically intercept remote signed URLs.

No FE actual page/player acceptance. Node gateway tests use controlled HTTP storage fixture, not real MinIO; no new PDF upload was done on Ubuntu in this task. Previous upload verification belongs to its own date/revision and is not a new PASS here.

Provider source: https://github.com/minio/minio/blob/07c3a429bfed433e49018cb0f78a52145d4bedeb/cmd/api-router.go (`corsHandler`, wildcard.MatchSimple; bucket CORS mutation rejected). Retest source deployment separately, then cookie login/GET/CSRF POST through FE proxy, storage signed PDF PUT→ETag→complete→VERIFIED.
