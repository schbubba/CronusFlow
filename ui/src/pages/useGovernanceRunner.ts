import { useCallback, useState, type MutableRefObject } from 'react';
import { errorState, type ErrorState } from '../components/shared/Feedback';

export function useGovernanceRunner(alive: MutableRefObject<boolean>) {
  const [mutationError, setMutationError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const resetMessages = useCallback(() => {
    setMutationError(null);
    setNotice(null);
  }, []);

  const runAction = useCallback(
    async (
      action: () => Promise<void>,
      successNotice: string,
    ): Promise<boolean> => {
      setBusy(true);
      setMutationError(null);
      setNotice(null);
      try {
        await action();
        if (alive.current) {
          setNotice(successNotice);
        }
        return true;
      } catch (cause) {
        if (alive.current) {
          setMutationError(errorState(cause));
        }
        return false;
      } finally {
        if (alive.current) {
          setBusy(false);
        }
      }
    },
    [alive],
  );

  return { busy, notice, mutationError, resetMessages, runAction };
}
