import { downloadPattern, maxInstallerSize, validLength } from './installer-store.mjs';

export { InstallerStore } from './installer-store.mjs';

const versionPattern = /^(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})$/;
const sha256Pattern = /^[a-f0-9]{64}$/;
const maxManifestSize = 64 * 1024;
const noCache = { 'Cache-Control': 'no-store' };
const encoder = new TextEncoder();
const signatureAlgorithm = { name: 'RSASSA-PKCS1-v1_5', hash: 'SHA-256' };

function base64Bytes(value) {
  if (typeof value !== 'string') throw new TypeError('Expected base64 text');
  return Uint8Array.from(atob(value), (character) => character.charCodeAt(0));
}

async function isPublisher(request, token) {
  const authorization = request.headers.get('authorization');
  if (!token || !authorization?.startsWith('Bearer ')) return false;
  const key = await crypto.subtle.importKey(
    'raw', encoder.encode(token), { name: 'HMAC', hash: 'SHA-256' }, false, ['verify']);
  const message = encoder.encode('Fylr release publisher');
  const supplied = await crypto.subtle.importKey(
    'raw', encoder.encode(authorization.slice(7) || ' '), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
  return crypto.subtle.verify('HMAC', key, await crypto.subtle.sign('HMAC', supplied, message), message);
}

async function validatedManifest(envelope, origin, publicKeyPem) {
  const bytes = base64Bytes(envelope.manifest);
  const signature = base64Bytes(envelope.signature);
  const key = await crypto.subtle.importKey('spki', base64Bytes(publicKeyPem.replace(
    /-----BEGIN PUBLIC KEY-----|-----END PUBLIC KEY-----|\s/g, '')), signatureAlgorithm, false, ['verify']);
  if (!await crypto.subtle.verify(signatureAlgorithm, key, signature, bytes)) return null;

  const manifest = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
  const { version, url, sha256, size, notes } = manifest;
  if (typeof version !== 'string' || !versionPattern.test(version) ||
      typeof sha256 !== 'string' || !sha256Pattern.test(sha256) ||
      !Number.isSafeInteger(size) || size < 1 || size > maxInstallerSize || typeof notes !== 'string') return null;
  const filename = `Fylr-${version}-${sha256}-x64-setup.exe`;
  return url === `${origin}/downloads/${filename}` ? { version, size, sha256, filename } : null;
}

function installerObject(env, filename) {
  return env.INSTALLERS.get(env.INSTALLERS.idFromName(filename));
}

async function publishRelease(request, env, hub, origin) {
  if (!env.FYLR_UPDATE_PUBLIC_KEY_PEM) return new Response('Service not configured', { status: 503 });
  const length = validLength(request, maxManifestSize);
  if (!length) return new Response('Invalid manifest length', { status: 413 });
  let envelope;
  let manifest;
  try {
    const bytes = await request.arrayBuffer();
    if (bytes.byteLength !== length) return new Response('Invalid manifest length', { status: 400 });
    const { manifest: data, signature } = JSON.parse(new TextDecoder().decode(bytes));
    envelope = { manifest: data, signature };
    manifest = await validatedManifest(envelope, origin, env.FYLR_UPDATE_PUBLIC_KEY_PEM);
  } catch {
    return new Response('Invalid signed manifest', { status: 400 });
  }
  if (!manifest) return new Response('Invalid signed manifest', { status: 400 });
  const stored = await installerObject(env, manifest.filename).fetch('https://installer.internal/metadata');
  const installer = stored.ok ? await stored.json() : null;
  if (installer?.size !== manifest.size || installer.sha256 !== manifest.sha256) {
    return new Response('Signed installer unavailable', { status: 409 });
  }
  return hub.fetch('https://release-hub.internal/publish', {
    method: 'POST',
    body: JSON.stringify({ version: manifest.version, envelope }),
  });
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    const { pathname, origin } = url;
    const { method } = request;
    const hub = env.RELEASE_HUB.get(env.RELEASE_HUB.idFromName('stable'));
    if (pathname === '/latest' && method === 'GET') return hub.fetch('https://release-hub.internal/latest');
    if (pathname === '/events' && method === 'GET') return hub.fetch(request);

    const download = downloadPattern.exec(pathname);
    if (download && versionPattern.test(download[2])) {
      if (method === 'PUT' && !await isPublisher(request, env.FYLR_UPDATE_PUBLISH_TOKEN)) {
        return new Response('Unauthorized', { status: 401 });
      }
      if (method === 'GET' || method === 'HEAD' || method === 'PUT') return installerObject(env, download[1]).fetch(request);
    }

    if (pathname === '/publish' && method === 'POST') {
      if (!await isPublisher(request, env.FYLR_UPDATE_PUBLISH_TOKEN)) {
        return new Response('Unauthorized', { status: 401 });
      }
      return publishRelease(request, env, hub, origin);
    }
    return new Response('Not found', { status: 404 });
  },
};

function compareVersions(left, right) {
  const a = left.split('.').map(Number);
  const b = right.split('.').map(Number);
  return a[0] - b[0] || a[1] - b[1] || a[2] - b[2];
}

export class ReleaseHub {
  constructor(ctx) {
    this.ctx = ctx;
  }

  async fetch(request) {
    const { pathname } = new URL(request.url);
    if (pathname === '/latest' && request.method === 'GET') {
      const latest = await this.ctx.storage.get('latest');
      return latest ? Response.json(latest.envelope, { headers: noCache }) :
        new Response('No release published', { status: 404, headers: noCache });
    }
    if (pathname === '/events' && request.method === 'GET') {
      if (request.headers.get('upgrade')?.toLowerCase() !== 'websocket') {
        return new Response('WebSocket required', { status: 426 });
      }
      if (this.ctx.getWebSockets().length >= 2048) return new Response('Connection limit', { status: 503 });
      const [client, server] = Object.values(new WebSocketPair());
      this.ctx.acceptWebSocket(server);
      return new Response(null, { status: 101, webSocket: client });
    }
    if (pathname === '/publish' && request.method === 'POST') {
      const release = await request.json();
      const result = await this.ctx.storage.transaction(async (transaction) => {
        const latest = await transaction.get('latest');
        const comparison = latest ? compareVersions(release.version, latest.version) : 1;
        if (comparison > 0) {
          await transaction.put('latest', release);
          return 'published';
        }
        if (comparison === 0 && release.envelope.manifest === latest.envelope.manifest &&
            release.envelope.signature === latest.envelope.signature) return 'published';
        return 'conflict';
      });
      if (result === 'conflict') return new Response('Version already published or superseded', { status: 409 });
      const signal = JSON.stringify({ type: 'release', version: release.version });
      for (const socket of this.ctx.getWebSockets()) {
        try { socket.send(signal); } catch {
          try { socket.close(1011, 'Delivery failed'); } catch { /* Socket already closed. */ }
        }
      }
      return new Response(null, { status: 204 });
    }
    return new Response('Not found', { status: 404 });
  }

  webSocketMessage(socket) {
    socket.close(1008, 'Messages are not accepted');
  }

  webSocketClose(socket, code) {
    // Reserved close codes from an abnormal disconnect cannot be echoed.
    socket.close(code === 1005 || code === 1006 || code === 1015 ? 1000 : code);
  }
}
