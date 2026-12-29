import { useCallback, useEffect, useRef, useState } from 'react';
import {
  api,
  type Organization,
  type OrganizationParentSummary,
} from '../../api/client';
import {
  hierarchyChildrenErrorMessage,
  hierarchyParentActionErrorMessage,
} from '../../lib/organizationHierarchy';

export type HierarchyActionResult =
  | { ok: true }
  | { ok: false; message: string; changed?: boolean };

type RefreshOrganizationData = (
  preferredId?: string,
  refreshIdentity?: boolean,
) => Promise<void>;

export function useOrganizationHierarchy(
  selected: Organization | null,
  refreshOrgData: RefreshOrganizationData,
) {
  const selectedId = selected?.organizationId ?? null;
  const alive = useRef(true);
  const generation = useRef(0);
  const [children, setChildren] = useState<OrganizationParentSummary[]>([]);
  const [childrenLoading, setChildrenLoading] = useState(false);
  const [childrenError, setChildrenError] = useState<string | null>(null);
  const [busy, setBusy] = useState<'set-parent' | 'clear-parent' | null>(
    null,
  );

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const loadChildren = useCallback(async () => {
    if (selectedId === null) {
      generation.current += 1;
      setChildren([]);
      setChildrenLoading(false);
      setChildrenError(null);
      return;
    }
    const current = ++generation.current;
    setChildren([]);
    setChildrenLoading(true);
    setChildrenError(null);
    try {
      const result = await api.organizationChildren(selectedId);
      if (!alive.current || current !== generation.current) {
        return;
      }
      setChildren(result.children);
    } catch (cause) {
      if (!alive.current || current !== generation.current) {
        return;
      }
      setChildren([]);
      setChildrenError(hierarchyChildrenErrorMessage(cause));
    } finally {
      if (alive.current && current === generation.current) {
        setChildrenLoading(false);
      }
    }
  }, [selectedId]);

  useEffect(() => {
    void loadChildren();
  }, [loadChildren]);

  const mutate = async (
    key: 'set-parent' | 'clear-parent',
    action: () => Promise<unknown>,
  ): Promise<HierarchyActionResult> => {
    if (selectedId === null) {
      return { ok: false, message: 'Select an organization first.' };
    }
    setBusy(key);
    let changed = false;
    try {
      await action();
      changed = true;
      await refreshOrgData(selectedId);
      return { ok: true };
    } catch (cause) {
      if (changed) {
        return {
          ok: false,
          changed: true,
          message:
            'The parent changed, but the organization list did not reload. Reload organizations to see the current state.',
        };
      }
      return {
        ok: false,
        message: hierarchyParentActionErrorMessage(
          cause,
          key === 'set-parent' ? 'set' : 'clear',
        ),
      };
    } finally {
      setBusy(null);
    }
  };

  const setParent = (parentOrganizationId: string) =>
    mutate('set-parent', () =>
      api.setOrganizationParent(selectedId!, parentOrganizationId),
    );

  const clearParent = () =>
    mutate('clear-parent', () =>
      api.clearOrganizationParent(selectedId!),
    );

  return {
    children,
    childrenLoading,
    childrenError,
    busy,
    loadChildren,
    setParent,
    clearParent,
  };
}
