import { newIdempotencyKey } from './operations/shared';

export function writeHeaders(prefix: string, etag?: string | null) {
  return {
    'Idempotency-Key': newIdempotencyKey(prefix),
    ...(etag ? { 'If-Match': etag } : {}),
  };
}
