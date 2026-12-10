import { createHash } from 'node:crypto';

// Fylr Setup carries the .NET Desktop Runtime installer (about 60 MiB).
export const maxInstallerSize = 96 * 1024 * 1024;
export const downloadPattern = /^\/downloads\/(Fylr-([0-9.]+)-([a-f0-9]{64})-x64-setup\.exe)$/;
const chunkSize = 512 * 1024;

export function validLength(request, maxLength) {
  const length = Number(request.headers.get('content-length'));
  return Number.isSafeInteger(length) && length > 0 && length <= maxLength ? length : null;
}

export class InstallerStore {
  constructor(ctx) {
    this.storage = ctx.storage;
    this.sql = ctx.storage.sql;
  }

  async fetch(request) {
    const { pathname } = new URL(request.url);
    const metadata = this.storage.kv.get('verified');
    if (pathname === '/metadata' && request.method === 'GET') {
      return metadata ? Response.json(metadata) : new Response(null, { status: 404 });
    }
    const download = downloadPattern.exec(pathname);
    if (!download) return new Response('Not found', { status: 404 });
    const [, filename, , sha256] = download;
    if (request.method === 'PUT') return this.upload(request, sha256, metadata);
    if ((request.method === 'GET' || request.method === 'HEAD') && metadata) {
      return this.download(request.method, filename, metadata);
    }
    return new Response('Installer not found', { status: 404 });
  }

  async upload(request, sha256, metadata) {
    const size = validLength(request, maxInstallerSize);
    if (!size || !request.body) return new Response('Invalid installer length', { status: 413 });
    if (metadata) {
      return metadata.sha256 === sha256 && metadata.size === size ? new Response(null, { status: 204 }) :
        new Response('Installer hash or length does not match', { status: 409 });
    }
    if (this.uploading) return new Response('An upload is in progress', { status: 409 });

    this.sql.exec('CREATE TABLE IF NOT EXISTS chunks (position INTEGER PRIMARY KEY, content BLOB NOT NULL)');
    const reader = request.body.getReader({ mode: 'byob' });
    this.uploading = true;
    let verified = false;
    try {
      // A disconnected request can leave chunks without the verified marker.
      this.sql.exec('DELETE FROM chunks');
      const hash = createHash('sha256');
      let bytes = 0;
      let position = 0;
      while (bytes < size) {
        const expected = Math.min(chunkSize, size - bytes);
        let chunk = new Uint8Array(expected);
        let filled = 0;
        while (filled < expected) {
          const result = await reader.read(chunk.subarray(filled));
          if (result.done) return new Response('Installer ended early', { status: 400 });
          chunk = new Uint8Array(result.value.buffer);
          filled += result.value.byteLength;
        }
        hash.update(chunk);
        this.sql.exec('INSERT INTO chunks VALUES (?, ?)', position++, chunk.buffer);
        bytes += filled;
      }
      if (!(await reader.read(new Uint8Array(1))).done || hash.digest('hex') !== sha256) {
        return new Response('Installer hash or length does not match', { status: 409 });
      }
      this.storage.kv.put('verified', { size, sha256 });
      verified = true;
      return new Response(null, { status: 204 });
    } finally {
      this.uploading = false;
      if (!verified) {
        this.sql.exec('DELETE FROM chunks');
        reader.cancel().catch(() => {});
      }
      reader.releaseLock();
    }
  }

  download(method, filename, { size, sha256 }) {
    const headers = new Headers({
      'Content-Length': String(size),
      'Content-Type': 'application/octet-stream',
      'Content-Disposition': `attachment; filename="${filename}"`,
      'Cache-Control': 'public, max-age=31536000, immutable',
      'ETag': `"${sha256}"`,
      'X-Content-Type-Options': 'nosniff',
    });
    if (method === 'HEAD') return new Response(null, { headers });

    let position = 0;
    const count = Math.ceil(size / chunkSize);
    const chunks = new ReadableStream({
      pull: (controller) => {
        const { content } = this.sql.exec('SELECT content FROM chunks WHERE position = ?', position++).one();
        controller.enqueue(new Uint8Array(content));
        if (position === count) controller.close();
      },
    });
    const body = typeof FixedLengthStream === 'undefined' ? chunks : chunks.pipeThrough(new FixedLengthStream(size));
    return new Response(body, { headers });
  }
}
