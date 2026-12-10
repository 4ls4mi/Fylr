import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash, generateKeyPairSync, sign } from 'node:crypto';
import { DatabaseSync } from 'node:sqlite';
import worker, { InstallerStore, ReleaseHub } from './worker.mjs';

const origin = 'https://fylr.example.test';
const token = 'release-test-token';
const keys = generateKeyPairSync('rsa', { modulusLength: 2048 });
const setup = Buffer.alloc(550 * 1024, 'Windows installer fixture');
const sha256 = createHash('sha256').update(setup).digest('hex');

function makeRelease(version, options = {}) {
  const filename = `Fylr-${version}-${sha256}-x64-setup.exe`;
  const manifest = Buffer.from(JSON.stringify({
    version, url: `${origin}/downloads/${filename}`, sha256, size: setup.length, notes: 'Update 🎉',
    ...options,
  }));
  return { filename, envelope: {
    manifest: manifest.toString('base64'),
    signature: sign('sha256', manifest, keys.privateKey).toString('base64'),
  } };
}

function fixture() {
  const messages = [];
  const data = new Map();
  const objects = new Map();
  const storage = { get: (key) => data.get(key), put: (key, value) => data.set(key, value) };
  const hub = new ReleaseHub({
    storage: { ...storage, transaction: (callback) => callback(storage) },
    getWebSockets: () => [{ send: (message) => messages.push(JSON.parse(message)) }],
  });
  const env = {
    FYLR_UPDATE_PUBLISH_TOKEN: token,
    FYLR_UPDATE_PUBLIC_KEY_PEM: keys.publicKey.export({ type: 'spki', format: 'pem' }),
    RELEASE_HUB: { idFromName: (id) => id, get: () => ({ fetch: (request, init) =>
      hub.fetch(request instanceof Request ? request : new Request(request, init)) }) },
    INSTALLERS: {
      idFromName: (filename) => filename,
      get(filename) {
        if (!objects.has(filename)) {
          const db = new DatabaseSync(':memory:');
          const kv = new Map();
          const sql = {
            exec(query, ...parameters) {
              const statement = db.prepare(query);
              const args = parameters.map((value) => value instanceof ArrayBuffer ? new Uint8Array(value) : value);
              if (query.startsWith('SELECT')) return { one: () => statement.get(...args) };
              statement.run(...args);
            },
          };
          const object = new InstallerStore({ storage: { sql, kv: { get: (key) => kv.get(key), put: (key, value) => kv.set(key, value) } } });
          objects.set(filename, { fetch: (request, init) => object.fetch(request instanceof Request ? request : new Request(request, init)) });
        }
        return objects.get(filename);
      },
    },
  };

  function request(path, method = 'GET', body = null, auth = token, declaredSize = body && Buffer.byteLength(body)) {
    const headers = new Headers();
    if (body) headers.set('content-length', declaredSize);
    if (auth) headers.set('authorization', `Bearer ${auth}`);
    return worker.fetch(new Request(`${origin}${path}`, { method, body, headers }), env);
  }

  return {
    messages, request,
    upload: (release) => request(`/downloads/${release.filename}`, 'PUT', setup),
    publish: (release) => request('/publish', 'POST', JSON.stringify(release.envelope)),
  };
}

test('uploads immutable installer, publishes signed manifest, and sends release notification', async () => {
  const publish = fixture();
  const release = makeRelease('1.2.3');
  assert.equal((await publish.request('/latest')).status, 404);
  assert.equal((await publish.request('/events')).status, 426);
  assert.equal((await publish.upload(release)).status, 204);
  assert.equal((await publish.upload(release)).status, 204);
  assert.equal((await publish.publish(release)).status, 204);
  const latest = await publish.request('/latest');
  assert.equal(latest.headers.get('cache-control'), 'no-store');
  assert.deepEqual(await latest.json(), release.envelope);
  assert.deepEqual(publish.messages, [{ type: 'release', version: '1.2.3' }]);

  const download = await publish.request(`/downloads/${release.filename}`);
  assert.equal(download.headers.get('content-length'), String(setup.length));
  assert.deepEqual(Buffer.from(await download.arrayBuffer()), setup);
  const head = await publish.request(`/downloads/${release.filename}`, 'HEAD');
  assert.equal(head.status, 200);
  assert.equal((await head.arrayBuffer()).byteLength, 0);
});

test('accepts same signed publication on retry and blocks stale or conflicting versions', async () => {
  const publish = fixture();
  const newest = makeRelease('1.10.0');
  const stale = makeRelease('1.9.0');
  const conflicting = makeRelease('1.10.0', { notes: 'New details' });
  for (const release of [stale, newest]) assert.equal((await publish.upload(release)).status, 204);
  assert.equal((await publish.publish(newest)).status, 204);
  assert.equal((await publish.publish(newest)).status, 204);
  assert.equal((await publish.publish(stale)).status, 409);
  assert.equal((await publish.publish(conflicting)).status, 409);
  assert.deepEqual(await (await publish.request('/latest')).json(), newest.envelope);
});

test('requires publisher credentials, matching signature, and uploaded signed bytes', async () => {
  const publish = fixture();
  const release = makeRelease('2.0.0');
  assert.equal((await publish.request('/publish', 'POST', JSON.stringify(release.envelope), 'wrong')).status, 401);
  assert.equal((await publish.request(`/downloads/${release.filename}`, 'PUT', setup, null)).status, 401);
  assert.equal((await publish.publish(release)).status, 409);
  assert.equal((await publish.upload(release)).status, 204);
  const mismatchedSize = makeRelease('2.0.0', { size: setup.length + 1 });
  assert.equal((await publish.publish(mismatchedSize)).status, 409);
  const anotherHost = makeRelease('2.0.0', { url: `https://example.com/downloads/${release.filename}` });
  assert.equal((await publish.publish(anotherHost)).status, 400);
  const altered = { ...release, envelope: { ...release.envelope, signature: 'YQ==' } };
  assert.equal((await publish.publish(altered)).status, 400);
  assert.equal((await publish.request('/latest')).status, 404);
  assert.deepEqual(publish.messages, []);
});

test('incomplete uploads stay unavailable and can be retried', async () => {
  const publish = fixture();
  const release = makeRelease('3.0.0');
  const path = `/downloads/${release.filename}`;
  assert.equal((await publish.request(path, 'PUT', setup.subarray(0, 530 * 1024), token, setup.length)).status, 400);
  assert.equal((await publish.request(path)).status, 404);
  assert.equal((await publish.publish(release)).status, 409);
  assert.equal((await publish.request(path, 'PUT', setup, token, 97 * 1024 * 1024)).status, 413);
  assert.equal((await publish.request(path, 'PUT', Buffer.alloc(setup.length))).status, 409);
  assert.equal((await publish.request(path)).status, 404);
  assert.equal((await publish.upload(release)).status, 204);
  assert.equal((await publish.publish(release)).status, 204);
});
