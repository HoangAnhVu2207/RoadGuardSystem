// Development-only signed S3 gateway. Never install in the production Funnel path.
import http from 'node:http';
import { pathToFileURL } from 'node:url';
import { pipeline } from 'node:stream';

export function validOrigin(value) {
  if (typeof value !== 'string' || /[\s\\%]/u.test(value) || value.endsWith('/')) return null;
  try {
    const url = new URL(value);
    if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password || url.pathname !== '/' || url.search || url.hash || url.hostname.includes('*')) return null;
    const raw = value.slice(value.indexOf('://') + 3);
    const port = url.port || (url.protocol === 'https:' ? '443' : '80');
    if (Number(port) < 1 || Number(port) > 65535) return null;
    if (raw.toLowerCase() !== url.host.toLowerCase() && raw.toLowerCase() !== `${url.hostname}:${port}`.toLowerCase()) return null;
    return url;
  } catch { return null; }
}

export function allowedOrigin(value, explicit = []) {
  const url = validOrigin(value);
  return !!url && (['localhost', '127.0.0.1'].includes(url.hostname.toLowerCase()) || explicit.includes(value));
}

const methods = ['PUT', 'GET', 'HEAD'];
const allowedHeaders = ['content-type', 'content-md5', 'x-amz-checksum-sha256', 'x-amz-content-sha256', 'range', 'if-match', 'if-none-match'];
const hop = ['connection', 'keep-alive', 'proxy-authenticate', 'proxy-authorization', 'te', 'trailer', 'transfer-encoding', 'upgrade'];
export function createGateway({ upstream, explicitOrigins = [] }) {
  const target = new URL(upstream);
  if (target.protocol !== 'http:' || target.username || target.password || target.pathname !== '/' || target.search || target.hash) throw new Error('Local gateway requires an explicit private HTTP upstream origin');
  if (explicitOrigins.some(x => !validOrigin(x))) throw new Error('Invalid explicit storage origin');
  return http.createServer((req, res) => {
    const origin = req.headers.origin;
    const allowed = allowedOrigin(origin, explicitOrigins);
    const cors = allowed ? { 'Access-Control-Allow-Origin': origin, 'Access-Control-Expose-Headers': 'ETag, Content-Length, Content-Range, Accept-Ranges', 'Vary': 'Origin' } : { 'Vary': 'Origin' };
    if (req.method === 'OPTIONS') {
      const method = req.headers['access-control-request-method'];
      const headers = (req.headers['access-control-request-headers'] || '').split(',').map(x => x.trim().toLowerCase()).filter(Boolean);
      if (!allowed || !methods.includes(method) || headers.some(x => !allowedHeaders.includes(x))) { res.writeHead(403, { 'Vary': 'Origin, Access-Control-Request-Method, Access-Control-Request-Headers' }); res.end(); return; }
      res.writeHead(204, { ...cors, 'Access-Control-Allow-Methods': methods.join(', '), 'Access-Control-Allow-Headers': headers.join(', '), 'Vary': 'Origin, Access-Control-Request-Method, Access-Control-Request-Headers' }); res.end(); return;
    }
    if (!methods.includes(req.method)) { res.writeHead(405, cors); res.end(); return; }
    // req.url is the raw signed request-target. Preserve Host, Content-Type and signed headers.
    // No API credentials, Set-Cookie, redirects, body buffering or URL/query rewriting.
    const headers = { ...req.headers };
    for (const key of [...hop, 'cookie', 'authorization']) delete headers[key];
    const proxy = http.request({ hostname: target.hostname, port: target.port || 80, method: req.method, path: req.url, headers }, response => {
      const output = { ...response.headers };
      for (const key of Object.keys(output)) if (key.startsWith('access-control-') || hop.includes(key) || key === 'set-cookie') delete output[key];
      output.vary = [...new Set((String(output.vary || '') + ',Origin').split(',').map(x => x.trim()).filter(Boolean))].join(', ');
      res.writeHead(response.statusCode, { ...output, ...cors, Vary: output.vary });
      pipeline(response, res, () => {});
    });
    proxy.setTimeout(120000, () => proxy.destroy());
    proxy.on('error', () => { if (!res.headersSent) res.writeHead(502, cors); res.end(); });
    res.on('close', () => { if (!res.writableFinished) proxy.destroy(); });
    pipeline(req, proxy, () => {});
  });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  if (process.env.RG_LOCAL_STORAGE_CORS !== '1') throw new Error('Development-only gateway requires RG_LOCAL_STORAGE_CORS=1');
  const explicitOrigins = (process.env.RG_STORAGE_EXPLICIT_ORIGINS || '').split(',').filter(Boolean);
  createGateway({ upstream: process.env.RG_STORAGE_UPSTREAM || 'http://minio:9000', explicitOrigins }).listen(Number(process.env.PORT || 9000), process.env.BIND_HOST || '127.0.0.1');
}
