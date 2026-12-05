import test from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import { once } from 'node:events';
import { createGateway, allowedOrigin } from './gateway.mjs';

test('URL parser permits only exact loopback hosts or configured explicit origins', () => {
  for (const x of ['http://localhost:3000', 'https://localhost:6123', 'http://127.0.0.1:1', 'https://127.0.0.1:65535']) assert.equal(allowedOrigin(x), true, x);
  for (const x of ['https://localhost.evil.com:3000', 'https://127.0.0.1.evil.com', 'http://127.1:3000', 'http://2130706433:3000', 'http://0x7f000001:3000', 'http://localhost:0', 'http://localhost:65536', 'http://localhost:/', 'http://localhost:3000/path', 'http://localhost:3000/', 'http://user@localhost:3000', 'http://localhost:3000?x=1', 'http://localhost:3000#x', 'http://localhost.:3000', 'http://[::1]:3000', 'null', '*', 'https://untrusted.invalid']) assert.equal(allowedOrigin(x), false, x);
  assert.equal(allowedOrigin('https://roadguard-fe-drone-web.vercel.app', ['https://roadguard-fe-drone-web.vercel.app']), true);
});

test('gateway streams exact signed target/host/body, owns CORS once and never forwards API credentials', async t => {
  const body = Buffer.from('%PDF-1.4\nSynthetic local CORS fixture\n%%EOF');
  let saved; let observed;
  const upstream = http.createServer((req, res) => {
    const chunks = []; req.on('data', b => chunks.push(b)); req.on('end', () => {
      observed = { host: req.headers.host, path: req.url, cookie: req.headers.cookie, authorization: req.headers.authorization, contentType: req.headers['content-type'] };
      if (req.method === 'PUT') saved = Buffer.concat(chunks);
      // Deliberately inject conflicting upstream CORS to test gateway's single ownership.
      res.writeHead(200, { 'ETag': '"fixture-etag"', 'Access-Control-Allow-Origin': '*', 'Access-Control-Allow-Credentials': 'true', 'Set-Cookie': 'bad=upstream', 'Content-Length': body.length });
      res.end(req.method === 'HEAD' ? undefined : body);
    });
  }); upstream.listen(0, '127.0.0.1'); await once(upstream, 'listening');
  const gateway = createGateway({ upstream: `http://127.0.0.1:${upstream.address().port}`, explicitOrigins: ['https://roadguard-fe-drone-web.vercel.app'] }); gateway.listen(0, '127.0.0.1'); await once(gateway, 'listening');
  t.after(() => { gateway.closeAllConnections(); gateway.close(); upstream.closeAllConnections(); upstream.close(); });
  const base = `http://127.0.0.1:${gateway.address().port}`; const target = '/private/path%20with%20space.pdf?partNumber=1&X-Amz-Signature=synthetic-not-a-secret%2Bvalue';
  for (const origin of ['http://localhost:3000', 'https://127.0.0.1:6123', 'https://roadguard-fe-drone-web.vercel.app']) {
    const pre = await fetch(base + target, { method: 'OPTIONS', headers: { Origin: origin, 'Access-Control-Request-Method': 'PUT', 'Access-Control-Request-Headers': 'content-type,x-amz-checksum-sha256' } });
    assert.equal(pre.status, 204); assert.equal(pre.headers.get('access-control-allow-origin'), origin); assert.equal(pre.headers.has('access-control-allow-credentials'), false);
    const put = await fetch(base + target, { method: 'PUT', headers: { Origin: origin, 'Content-Type': 'application/pdf', Cookie: 'API=must-not-forward', Authorization: 'Bearer must-not-forward' }, body });
    assert.equal(put.status, 200); await put.arrayBuffer(); assert.deepEqual(saved, body); assert.equal(observed.path, target); assert.equal(observed.host, new URL(base).host); assert.equal(observed.contentType, 'application/pdf'); assert.equal(observed.cookie, undefined); assert.equal(observed.authorization, undefined);
    assert.equal(put.headers.get('access-control-allow-origin'), origin); assert.equal(put.headers.has('access-control-allow-credentials'), false); assert.match(put.headers.get('access-control-expose-headers'), /ETag/); assert.equal(put.headers.get('etag'), '"fixture-etag"'); assert.equal(put.headers.has('set-cookie'), false); assert.match(put.headers.get('vary'), /Origin/);
    for (const method of ['GET', 'HEAD']) { const r = await fetch(base + target, { method, headers: { Origin: origin } }); assert.equal(r.status, 200); assert.equal(r.headers.get('access-control-allow-origin'), origin); await r.arrayBuffer(); }
  }
  for (const headers of [{ Origin: 'https://localhost.evil.com:3000', 'Access-Control-Request-Method': 'PUT' }, { Origin: 'http://localhost:3000', 'Access-Control-Request-Method': 'DELETE' }, { Origin: 'http://localhost:3000', 'Access-Control-Request-Method': 'PUT', 'Access-Control-Request-Headers': 'authorization' }]) {
    const r = await fetch(base + target, { method: 'OPTIONS', headers }); assert.equal(r.status, 403); assert.equal(r.headers.has('access-control-allow-origin'), false);
  }
});
