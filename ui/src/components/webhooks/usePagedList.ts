import { useEffect, useRef, useState } from 'react';
import { errorMessage } from '../../lib/format';

export function usePagedList<T>(
  fetchPage: (cursor?: string) => Promise<{
    items: T[];
    nextCursor?: string | null;
  }>,
  key: string,
) {
  const [items, setItems] = useState<T[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [reloadToken, setReloadToken] = useState(0);
  const request = useRef(0);
  const fetchRef = useRef(fetchPage);
  fetchRef.current = fetchPage;

  useEffect(() => {
    const id = ++request.current;
    setItems([]);
    setNextCursor(null);
    setLoading(true);
    setLoadingMore(false);
    setError(null);
    fetchRef
      .current()
      .then((page) => {
        if (id !== request.current) {
          return;
        }
        setItems(page.items);
        setNextCursor(page.nextCursor ?? null);
      })
      .catch((cause: unknown) => {
        if (id === request.current) {
          setError(errorMessage(cause));
        }
      })
      .finally(() => {
        if (id === request.current) {
          setLoading(false);
        }
      });
    return () => {
      request.current += 1;
    };
  }, [key, reloadToken]);

  const loadMore = async () => {
    if (!nextCursor || loadingMore) {
      return;
    }
    const id = request.current;
    setLoadingMore(true);
    try {
      const page = await fetchRef.current(nextCursor);
      if (id !== request.current) {
        return;
      }
      setItems((current) => [...current, ...page.items]);
      setNextCursor(page.nextCursor ?? null);
      setError(null);
    } catch (cause: unknown) {
      if (id === request.current) {
        setError(errorMessage(cause));
      }
    } finally {
      if (id === request.current) {
        setLoadingMore(false);
      }
    }
  };

  return {
    items,
    nextCursor,
    loading,
    loadingMore,
    error,
    reload: () => setReloadToken((value) => value + 1),
    loadMore,
  };
}
