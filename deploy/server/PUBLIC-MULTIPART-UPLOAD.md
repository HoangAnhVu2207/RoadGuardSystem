# Public multipart upload incident — 2026-11-29

Base observed after fetch: `60986565a54f0faacc7897adb5f77473bdcc4fd4` on develop/huy-review/deploy. Owner assignment attachment 69dcdf5a-efe2-4b44-bf20-e2ae7127e717 permits bounded runtime configuration repair, not code rollout or deploy push. Main WIP remains untouched. This runbook/template is **prepared, not applied**. No production code/config/schema/auth/TTL/idempotency change.

## Evidence and remaining blocker

| Evidence | Result / boundary |
|---|---|
| Client machine -> `https://roadguardsystem.tail79aea8.ts.net/health`, normal TLS verification | HTTP 200; proves API reachability only, not upload or runtime SHA |
| Same machine -> `https://192.168.1.11:9443/minio/health/live` | curl exit 28, connect timeout after 5 seconds, HTTP 000; no TLS/HTTP response |
| SSH BatchMode + StrictHostKeyChecking, documented `dev@100.81.253.113` and `dev@192.168.1.11` | Both port 22 connect timeouts; no SSH session/config read or write |
| FE report | part-urls 200, URL origin `https://192.168.1.11:9443`, browser ERR_CONNECTION_TIMED_OUT. Actual signed response not obtained in this task; no signed query retained |
| Runtime image/revision, effective overrides, Funnel routes, TLS chain at storage, CORS, actual FE origin | UNKNOWN: server inaccessible. Source revision and health are not runtime-revision proof |

The advertised LAN origin is not reachable from this client. Failure precedes CORS/signature/HTTP classification. It is consistent with a LAN PublicEndpoint advertised to a public client, but the effective configuration and routing root cause remain unverified. Do not label this timeout as CORS, bad certificate or SignatureDoesNotMatch. No successful public PUT/ETag/complete/VERIFIED is claimed.

Minimum remaining input/access: restore the already-authorized operations path to this known server (or have its administrator run the bounded readback below), identify actual Web Origin, verified public S3 route and a permitted disposable upload namespace/account. Do not send passwords, keys or signed URLs in chat. No need to install Tailscale on end-user devices to upload publicly.

## What source proves

- `RoadGuardSystem.Repositories/Implementations/Storage/MinioUploadObjectStorage.cs`: CreateClient(presigning:true) uses configured PublicEndpoint, otherwise Endpoint. Internal initiate/complete/verify/read use Endpoint. ForcePathStyle=true; region us-east-1; PresignPartsAsync uses PUT, explicit UseSsl protocol, part number and multipart upload ID. Configure PublicEndpoint HTTPS and UseSsl=true consistently; do not edit the returned URL after signing.
- `deploy/server/setup.py` is historical LAN setup: PublicEndpoint `https://{host}:9443`, storage CORS origin `https://{host}:8443`. These are not observed runtime values. Do not rerun setup/bootstrap.
- Source compose mounts `/etc/roadguard/application.json` into API appsettings.Production.json and `/etc/roadguard/storage.env` into MinIO. Actual active compose/overrides/env may differ. Ordinary configuration order permits environment overrides; inspect the running container's allowlisted endpoint fields before editing a mounted file.
- Source default part size is 8 MiB, signed URL lifetime 15 minutes and session lifetime 24 hours in UploadSessionOptions. Runtime overrides/session.partSizeBytes are authoritative; keep them unchanged.

## Bounded runtime readback (administrator, no mutations)

First `hostname`, `readlink -f /opt/roadguard/current`, active-release and `docker ps --format '{{.Names}} {{.Image}} {{.Status}}'`. Confirm host roadguardsystem and exact active release before using its scripts. No full docker inspect/config/env dump.

For the verified API container, inspect only image and endpoint overrides/mount path:

```bash
docker inspect --format '{{.Image}}' "$API_CONTAINER"
docker inspect --format '{{range .Mounts}}{{if eq .Destination "/app/appsettings.Production.json"}}{{println .Source}}{{end}}{{end}}' "$API_CONTAINER"
docker inspect --format '{{range .Config.Env}}{{$name := index (split . "=") 0}}{{if or (eq $name "MinioStorage__Endpoint") (eq $name "MinioStorage__PublicEndpoint") (eq $name "MinioStorage__UseSsl")}}{{println .}}{{end}}{{end}}' "$API_CONTAINER"
```

Keep this output private if deployment-specific configuration is sensitive. Do not substitute `docker inspect` without format, `docker compose config`, `cat server.env` or entire appsettings. Read only selected fields in the actual mounted JSON:

```bash
sudo python3 - /ACTUAL/MOUNTED/application.json <<'PY'
import json, sys
with open(sys.argv[1], encoding='utf-8-sig') as stream:
    value = json.load(stream)
storage = value.get('MinioStorage', {})
print({k: storage.get(k) for k in ('Endpoint', 'PublicEndpoint', 'UseSsl')})
print('ApiAllowedOrigins:', value.get('ServerDeployment', {}).get('AllowedOrigins'))
PY
```

Read `tailscale serve status --json` / `tailscale funnel status --json` privately: record routing host/port/target only; never reset existing Funnel config. Inspect `ss -ltn` for API/storage/proxy ports. Select only MINIO_API_CORS_ALLOW_ORIGIN from the running MinIO env, not root credentials. Compare exact scheme/host/port from FE Network Origin. Inspect certificates with normal verification and the known private CA/SAN for upstream; never use -k or an insecure Funnel upstream.

## Prepared repair, conditional on those observations

1. Back up the exact affected private application/storage/proxy/Funnel configuration into a root-only incident directory under `/etc/roadguard`, preserving file ownership/modes. Record the old endpoint and service/image IDs privately. No DB backup/migration or DB mutation is required for an endpoint/CORS change; do not stop SQL or change volumes.
2. Reuse an existing reachable public HTTPS S3 route if present. If absent and existing edge permits a dedicated origin/port, prepare [public-upload.nginx.conf.example](public-upload.nginx.conf.example) using observed upstream, CA and certificate SAN, an unused loopback port, and actual maximum part bytes. This is a placeholder template, not an installed/validated server config. Do not guess hostname, public port or upstream TLS name. Do not add a path prefix, rewrite query, strip port from Host or redirect signed PUT.
3. Tailscale Funnel supports public ports 443/8443/10000; that does **not** establish that any alternative port is configured/available here. Preserve API origin on its existing route. Validate an available storage listener/edge capability first; do not open router ports, publish console 9001, expose SQL or create a public bucket. Proposed edge path: verified public TLS -> loopback proxy -> verified private MinIO HTTPS. Proxy permits PUT/OPTIONS only and denies /minio/. Existing authenticated API continues internal reads/completion. This template deliberately does not introduce a public file download API.
4. MinIO is the sole CORS responder in this option. Set MINIO_API_CORS_ALLOW_ORIGIN to the exact observed comma-separated Web origins (no wildcard). Keep all other storage.env values/permissions unchanged. Verify OPTIONS allows actual requested headers/method PUT, PUT exposes ETag, and error responses follow the intended policy. Proxy must forward Origin unchanged and must not add conflicting ACAO. Verify that the edge preserves the original signed Host (including a non-default port) on arrival at the proxy; $http_host cannot recover a Host already rewritten by an earlier hop. Do not assume the setting proves browser behavior or assume bucket CORS tooling is supported by the pinned server.
5. Test proxy syntax with `nginx -t` after all placeholders are filled, then validate upstream TLS and public OPTIONS from an external client before switching the signer. No timeout changes are proposed to fix a connect failure. Streaming is enabled with HTTP/1.1 and buffering off; body limit comes from actual part-size policy. Signed query is excluded from access/error logs by this template; verify the outer edge also does not log queries.
6. Change **only** MinioStorage.PublicEndpoint at its effective source to the verified HTTPS origin. Leave internal Endpoint, credentials, bucket, UseSsl=true, part sizing, TTLs and database options as verified. If an env override wins, edit the managed override rather than an ignored JSON file. If UseSsl is currently false, diagnose protocol mismatch and coordinate both HTTPS settings; do not silently change the internal protocol. Keep InitializeOnStartup/SeedDevelopmentUsers unchanged.
7. Reload only the affected proxy; MinIO env changes require controlled recreate of MinIO only, API startup configuration requires recreate/restart API only. Use the active release's existing compose files, env-file, project and profiles, with --no-build --no-deps and existing images/mounts after inspecting the management commands. Do not run `manage.sh update`, build a new code release, down -v, reset Funnel or recreate SQL. No blind command is supplied before the actual active deployment files are known. Check host resources/maintenance lock and coordinate the brief impact; preserve a usable old configuration.
8. Read back effective endpoints, same image IDs, unchanged DB/volume mounts and health. A config fix is not a source release or proof of end-to-end upload. No runtime step in this section has been executed by this task.

Rollback: restore only those backed-up endpoint/CORS/proxy/edge settings and prior service configuration, restart/recreate only the components changed using the same images. Preserve all objects/multipart IDs/DB, do not restore a DB to undo config, and do not reverse unrelated edge rules. Newly issued public URLs may cease to route after rollback; recover through the receipt rules below, never URL string edits. No endpoint should be declared fixed until public end-to-end verification succeeds.

## Exact FE receipt/recovery contract

`UploadService.GetPartUrlsAsync`: fingerprint is SHA-256 of uploadId in N format plus sorted part numbers. Repository key scope is actor + project + operation UploadPartUrlsIssued + key. Receipt is `{objectKey, storageUploadId, partNumbers, expiresAt}`; it does **not** store a signed URL/host. Storage PresignPartsAsync runs again after receipt authority/state checks, using current storage configuration and original receipt expiry.

- Connection timeout before/after PUT does not prove absence of an uploaded part. Stop duplicate part requests; retain uploadId/key/body and original session/capture/admission identity. After runtime signer changes, replay the **same** part-urls key and same part-number body while the receipt remains valid. It reconstructs URLs using current PublicEndpoint, preserving expiry/multipart; do not extend TTL or rewrite URLs.
- Expired accepted receipt returns **409 upload_part_urls_expired** with failure metadata, including renewalAllowed. When true, persist a new key for the next issuance for the same upload and intended parts. Do not change the key on ordinary timeout/provider 403. Renewed expiry remains capped by session expiry.
- Changed body under the same key is **409 idempotency_key_reused**; no borrowed receipt metadata. Terminal/expired/cancelled session is **409 upload_session_not_uploadable**, renewalAllowed=false. Multipart mismatch is **409 upload_part_urls_multipart_conflict**, renewalAllowed=false. Source/state/current authority remain enforced before/after signing. Storage provider failure remains **503 upload_storage_unavailable**, not proof that renewal is allowed.
- Read GET `/api/v1/uploads/{uploadId}` with the current permitted API session to reconcile state. Follow existing complete/cancel/readback protocol. Do not cancel real user uploads or erase a Mobile signed batch/queue to fix routing. Only a permitted disposable test upload may be cancelled/recreated when terminal state requires a new upload; preserve durable request identity until result is reconciled.
- API Web document POSTs use its existing cookie/CSRF/Idempotency-Key rules. Signed storage PUT uses the returned URL and exact required headers/bytes, **no API Bearer or cookies** (`credentials: 'omit'`). Keep ETag exactly as returned for complete.

## End-to-end acceptance, NOT RUN on deploy

Use permitted disposable data only. Actual uploadId is response `id`; file identity is response `fileId`. For pre-project DOCUMENT use POST `/api/v1/projects/handover-upload-intents`, then the existing upload part/complete/read and project-finalization protocol in [PROJECT-CREATE-WEB-COOKIE](../fe-handoff/PROJECT-CREATE-WEB-COOKIE.md). Do not create a shared production project to smoke without an approved test namespace.

From client network outside Ubuntu LAN:
1. Create valid owned upload/intent with correct hash/size/MIME and durable key. Request part-urls with durable key and `{"partNumbers":[1]}`; keep whole signed response private/in memory. Report only origin, part number and expiresAt.
2. OPTIONS the exact URL with actual Origin, requested method PUT and real Access-Control-Request-Headers. Check allowed origin, method/headers and no conflicting duplicates. Repeat with disallowed Origin; it must not be authorized. Never print the URL/query in shell history/logs.
3. PUT exact bytes with a client that validates public TLS and does not forward API credentials. Check 2xx, ETag header and Access-Control-Expose-Headers includes ETag. Error response/preflight must have the intended CORS policy. An HTTP test does not prove browser JavaScript can read ETag.
4. Complete with the exact ETag via authorized API, preserving key/headers. Read until VERIFIED or bounded failure, not health/part-urls 200. Compare expected size/hash/MIME and file scope; wrong actor/project must be denied.
5. Test replay/renewal separately without touching user receipts. Check API internal verification operates on the same storage object. Browser actual origin and Mobile external network remain acceptance requirements.
6. Only after verified document, FE retests the project command using current upload ETag/current aggregate tokens. If not executed: say “upload VERIFIED; project step needs FE retest”. This task has not achieved even the public PUT/VERIFIED step due to unavailable server access.

## Conditional application patch

The managed JSON change, **after** observing and validating the reachable public origin, is only:

```diff
 MinioStorage.Endpoint:       unchanged internal endpoint
-MinioStorage.PublicEndpoint: old observed signing origin
+MinioStorage.PublicEndpoint: VERIFIED_PUBLIC_HTTPS_STORAGE_ORIGIN
 MinioStorage.UseSsl:         true (verify current effective value first)
```

This is a property patch, not a replacement application.json and not an instruction to install a literal placeholder. Preserve other fields byte-for-byte where possible and root-only ownership/mode. If the managed env overrides JSON, apply the same single-key change to that managed source. The proxy example is separately conditional; no new external storage origin has been selected or provisioned in this task.

## References and status

Primary references: [nginx proxy module](https://nginx.org/en/docs/http/ngx_http_proxy_module.html) (no URI proxy_pass, Host, streaming); [AWS presigned troubleshooting](https://docs.aws.amazon.com/AmazonS3/latest/userguide/using-presigned-url.html) (method/headers/query must match); [Funnel ports](https://tailscale.com/docs/reference/tailscale-cli/funnel); [pinned MinIO API config](https://github.com/minio/minio/blob/07c3a429bfed433e49018cb0f78a52145d4bedeb/internal/config/api/api.go). External docs support the conditional design, not the unobserved runtime.

**Runtime fix BLOCKED** by both documented SSH paths timing out. Actual public storage route, FE Origin, runtime SHA/image/TLS/CORS and permitted test upload still require readback. Template/runbook prepared only; do not report production upload repaired. No new API, migration or code rollout; no deploy push. Source documentation may be published to huy-review/develop under the owner's scope, with runtime still unchanged.

Local checks: HandoffPresignTests 2 PASS / 0 FAIL / 0 SKIP, Release/analyzers and TRX gate passed. These existing tests cover HTTP public-address selection/fallback and unchanged internal endpoint only, not HTTPS/proxy/real MinIO. They were rebuilt/run in the preserved FIELD worktree at the same unchanged production base 6098656; this incident worktree changes docs/template only. Documentation guidance scripts, link checks, static template invariants and diff check passed. NGINX syntax with real substituted config, TLS storage/edge, CORS browser, public PUT/complete/VERIFIED and project creation remain NOT RUN. No runtime write or deploy push occurred.
