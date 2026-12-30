import { describe, expect, it } from 'vitest';
import {
  beginRequest,
  cancelRequest,
  isRequestCurrent,
  settleRelations,
} from './relationLoad';

describe('relationLoad', () => {
  it('accepts only the newest request and rejects canceled requests', () => {
    const counter = { current: 0 };
    const alive = { current: true };
    const first = beginRequest(counter);
    expect(first).toBe(1);
    expect(isRequestCurrent(alive, counter, first)).toBe(true);

    const second = beginRequest(counter);
    expect(second).toBe(2);
    expect(isRequestCurrent(alive, counter, first)).toBe(false);
    expect(isRequestCurrent(alive, counter, second)).toBe(true);

    cancelRequest(counter);
    expect(isRequestCurrent(alive, counter, second)).toBe(false);
  });

  it('does not accept requests after the page is no longer alive', () => {
    const counter = { current: 0 };
    const requestId = beginRequest(counter);
    expect(isRequestCurrent({ current: false }, counter, requestId)).toBe(
      false,
    );
  });

  it('keeps fulfilled relations and records failures by item id', async () => {
    const items = [{ id: 'a' }, { id: 'b' }, { id: 'c' }];
    const firstError = new Error('first');
    const secondError = new Error('second');
    const result = await settleRelations(
      items,
      async (item) => {
        if (item.id === 'a') {
          throw firstError;
        }
        if (item.id === 'b') {
          return 'b-value';
        }
        throw secondError;
      },
      (item) => item.id,
    );

    expect(result.entries).toEqual([{ item: items[1], value: 'b-value' }]);
    expect(result.errorsById).toEqual({
      a: firstError,
      c: secondError,
    });
    expect(result.firstError).toBe(firstError);
    expect(result.hasErrors).toBe(true);
  });

  it('returns no error when every relation succeeds', async () => {
    const items = [{ id: 'a' }];
    const result = await settleRelations(
      items,
      async () => 42,
      (item) => item.id,
    );

    expect(result).toEqual({
      entries: [{ item: items[0], value: 42 }],
      errorsById: {},
      firstError: null,
      hasErrors: false,
    });
  });
});
