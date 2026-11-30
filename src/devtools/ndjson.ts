/**
 * Newline-delimited JSON framing for the DevTools pipe, split from the client so UTF-8 chunk splits,
 * blank lines and the oversize-line guard can be unit tested without a socket.
 */

import { StringDecoder } from 'string_decoder';

/**
 * Hard cap on one NDJSON line. Engine responses (e.g. a deep `VisualTree.enumerate`) legitimately exceed
 * the engine's 64 KB inbound limit; this only stops an unterminated stream growing the buffer forever.
 */
export const MAX_LINE_BYTES = 32 * 1024 * 1024;

export class NdjsonParseError extends Error { }

/**
 * Accumulates socket chunks and emits one parsed JSON value per complete line.
 *
 * Decoding is done through a {@link StringDecoder} so a multi-byte character
 * straddling two chunks is held back rather than corrupted.
 */
export class NdjsonFramer {
    private readonly decoder = new StringDecoder('utf8');
    private buffer = '';

    /**
     * Feeds a chunk and returns every JSON value completed by it. Blank lines are skipped; invalid JSON
     * throws, since silently dropping a response would leave its request pending until it times out.
     */
    push(chunk: Buffer | string): unknown[] {
        this.buffer += typeof chunk === 'string' ? chunk : this.decoder.write(chunk);

        if (this.buffer.length > MAX_LINE_BYTES) {
            const size = this.buffer.length;
            this.buffer = '';
            throw new NdjsonParseError(
                `DevTools stream exceeded ${MAX_LINE_BYTES} bytes without a newline (${size} buffered); dropping connection.`
            );
        }

        const messages: unknown[] = [];
        let newlineIndex = this.buffer.indexOf('\n');

        while (newlineIndex !== -1) {
            // Tolerate CRLF as well as LF.
            const raw = this.buffer.slice(0, newlineIndex).replace(/\r$/, '');
            this.buffer = this.buffer.slice(newlineIndex + 1);

            if (raw.trim().length > 0) {
                try {
                    messages.push(JSON.parse(raw));
                } catch (err) {
                    const detail = err instanceof Error ? err.message : String(err);
                    throw new NdjsonParseError(`Malformed JSON on DevTools pipe: ${detail}`);
                }
            }

            newlineIndex = this.buffer.indexOf('\n');
        }

        return messages;
    }

    /** Number of bytes buffered awaiting a newline. Exposed for diagnostics. */
    get pending(): number {
        return this.buffer.length;
    }

    reset(): void {
        this.buffer = '';
    }
}

/** Serializes a JSON-RPC message as a single NDJSON line. */
export function encodeNdjson(message: unknown): string {
    return JSON.stringify(message) + '\n';
}
