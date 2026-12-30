export interface RequestCounter {
  current: number;
}

export interface LivenessFlag {
  current: boolean;
}

export interface SettledRelationResult<TItem, TValue> {
  entries: { item: TItem; value: TValue }[];
  errorsById: Record<string, unknown>;
  firstError: unknown | null;
  hasErrors: boolean;
}

export function beginRequest(counter: RequestCounter): number {
  const requestId = counter.current + 1;
  counter.current = requestId;
  return requestId;
}

export function cancelRequest(counter: RequestCounter): void {
  counter.current += 1;
}

export function isRequestCurrent(
  alive: LivenessFlag,
  counter: RequestCounter,
  requestId: number,
): boolean {
  return alive.current && counter.current === requestId;
}

export async function settleRelations<TItem, TValue>(
  items: readonly TItem[],
  load: (item: TItem) => Promise<TValue>,
  idOf: (item: TItem) => string,
): Promise<SettledRelationResult<TItem, TValue>> {
  const settled = await Promise.allSettled(
    items.map((item) => load(item)),
  );
  const entries: { item: TItem; value: TValue }[] = [];
  const errorsById: Record<string, unknown> = {};
  let firstError: unknown | null = null;
  let hasErrors = false;
  for (let index = 0; index < settled.length; index += 1) {
    const result = settled[index];
    const item = items[index];
    if (result.status === 'fulfilled') {
      entries.push({ item, value: result.value });
    } else {
      hasErrors = true;
      errorsById[idOf(item)] = result.reason;
      if (firstError === null) {
        firstError = result.reason;
      }
    }
  }
  return { entries, errorsById, firstError, hasErrors };
}
