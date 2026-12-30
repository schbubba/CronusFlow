import { useCallback, useEffect, useRef, useState } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type Organization,
  type OrganizationUnitHistoryEntry,
  type OrganizationUnitTreeNode,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import { errorMessage } from '../lib/format';
import {
  descendantUnitIds,
  flattenUnitTree,
  unitTypeLabel,
} from '../lib/organizationStructure';
import {
  OrganizationRelationshipsCard,
  useOrganizationRelationships,
} from '../components/organizations/OrganizationRelationshipsCard';
import { OrganizationStructureTree } from '../components/organizations/OrganizationStructureTree';
import {
  OrganizationUnitDialog,
  type UnitDialogMode,
  type UnitDialogPayload,
} from '../components/organizations/OrganizationUnitDialog';

export function OrganizationStructurePage() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const alive = useRef(true);

  const [organizations, setOrganizations] = useState<Organization[]>([]);
  const [organizationsLoading, setOrganizationsLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);

  const [tree, setTree] = useState<OrganizationUnitTreeNode[]>([]);
  const [treeOrganizationId, setTreeOrganizationId] = useState('');
  const [treeLoading, setTreeLoading] = useState(false);
  const [treeError, setTreeError] = useState<ErrorState | null>(null);
  const [includeArchived, setIncludeArchived] = useState(false);

  const [dialogMode, setDialogMode] = useState<UnitDialogMode | null>(null);
  const [dialogBusy, setDialogBusy] = useState(false);
  const [dialogError, setDialogError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const [historyUnit, setHistoryUnit] = useState<{
    unitId: string;
    name: string;
  } | null>(null);
  const [history, setHistory] = useState<OrganizationUnitHistoryEntry[]>([]);
  const [historyLoading, setHistoryLoading] = useState(false);
  const [historyError, setHistoryError] = useState<ErrorState | null>(null);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const selected =
    organizations.find(
      (organization) => organization.organizationId === organizationId,
    ) ?? null;
  const canRead =
    selected?.permissions.includes('organization.structure.read') ?? false;
  const canManage =
    selected?.permissions.includes('organization.structure.manage') ?? false;
  const {
    relationships,
    error: relationshipsError,
    refresh: loadRelationships,
  } = useOrganizationRelationships(organizationId, canRead);
  const treeRequest = useRef(0);
  const historyRequest = useRef(0);

  useEffect(() => {
    let active = true;
    setOrganizationsLoading(true);
    setLoadError(null);
    api
      .organizations()
      .then((list) => {
        if (!active) {
          return;
        }
        setOrganizations(list);
        if (!list.some((item) => item.organizationId === organizationId)) {
          setLoadError({
            message: `Organization '${organizationId}' was not found or is not visible to your session.`,
            requestId: null,
          });
        }
      })
      .catch((cause) => {
        if (active) {
          setOrganizations([]);
          setLoadError(errorState(cause));
        }
      })
      .finally(() => {
        if (active) {
          setOrganizationsLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [organizationId]);

  useEffect(() => {
    treeRequest.current += 1;
    historyRequest.current += 1;
    setTree([]);
    setTreeOrganizationId(organizationId);
    setTreeError(null);
    setHistoryUnit(null);
    setHistory([]);
    setHistoryError(null);
    setDialogMode(null);
    setNotice(null);
  }, [organizationId]);

  const loadTree = useCallback(async () => {
    const request = ++treeRequest.current;
    if (!organizationId || !canRead) {
      setTree([]);
      setTreeOrganizationId(organizationId);
      setTreeLoading(false);
      setTreeError(null);
      return;
    }
    setTreeLoading(true);
    setTreeError(null);
    try {
      const result = await api.organizationUnitTree(organizationId, {
        includeArchived,
      });
      if (alive.current && request === treeRequest.current) {
        setTree(result.tree);
        setTreeOrganizationId(organizationId);
      }
    } catch (cause) {
      if (alive.current && request === treeRequest.current) {
        setTree([]);
        setTreeError(errorState(cause));
      }
    } finally {
      if (alive.current && request === treeRequest.current) {
        setTreeLoading(false);
      }
    }
  }, [canRead, includeArchived, organizationId]);

  useEffect(() => {
    void loadTree();
  }, [loadTree]);

  const loadHistory = useCallback(
    async (unitId: string, name: string) => {
      if (!organizationId) {
        return;
      }
      const request = ++historyRequest.current;
      setHistoryUnit({ unitId, name });
      setHistoryLoading(true);
      setHistoryError(null);
      try {
        const result = await api.organizationUnitHistory(
          organizationId,
          unitId,
        );
        if (alive.current && request === historyRequest.current) {
          setHistory(result.history);
        }
      } catch (cause) {
        if (alive.current && request === historyRequest.current) {
          setHistory([]);
          setHistoryError(errorState(cause));
        }
      } finally {
        if (alive.current && request === historyRequest.current) {
          setHistoryLoading(false);
        }
      }
    },
    [organizationId],
  );

  const openCreate = (parentUnitId: string | null = null) => {
    setDialogError(null);
    setDialogMode({ kind: 'create', parentUnitId });
  };

  const submitDialog = async (payload: UnitDialogPayload) => {
    setDialogBusy(true);
    setDialogError(null);
    setNotice(null);
    try {
      if (payload.kind === 'create') {
        const created = await api.createOrganizationUnit(
          organizationId,
          payload.body,
        );
        setNotice(`Unit "${created.name}" created.`);
      } else if (payload.kind === 'edit') {
        const updated = await api.updateOrganizationUnit(
          organizationId,
          payload.unitId,
          payload.body,
        );
        setNotice(`Unit "${updated.name}" updated.`);
      } else if (payload.kind === 'move') {
        const moved = await api.moveOrganizationUnit(
          organizationId,
          payload.unitId,
          payload.body,
        );
        setNotice(`Unit "${moved.name}" moved.`);
      } else {
        const archived = await api.archiveOrganizationUnit(
          organizationId,
          payload.unitId,
          payload.body,
        );
        setNotice(`Unit "${archived.name}" archived.`);
      }
      setDialogMode(null);
      await loadTree();
      if (historyUnit) {
        await loadHistory(historyUnit.unitId, historyUnit.name);
      }
    } catch (cause) {
      setDialogError(errorMessage(cause));
    } finally {
      setDialogBusy(false);
    }
  };

  const displayedTree =
    treeOrganizationId === organizationId ? tree : [];
  const flatUnits = flattenUnitTree(displayedTree);
  const excludedParentIds =
    dialogMode?.kind === 'move'
      ? descendantUnitIds(displayedTree, dialogMode.unit.unitId)
      : new Set<string>();
  const parentUnitName = (parentUnitId: string | null) =>
    parentUnitId === null
      ? 'No parent'
      : (flatUnits.find((unit) => unit.unitId === parentUnitId)?.name ??
        parentUnitId);

  return (
    <section className="page">
      <PageHeader
        title="Organization structure"
        description={
          selected
            ? `Units and separate-organization relationships for ${selected.name}.`
            : 'Units and separate-organization relationships.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationsLoading && (
        <LoadingState label="Loading organization structure…" />
      )}

      {!organizationsLoading && loadError && (
        <ErrorNotice error={loadError} />
      )}

      {!organizationsLoading && !loadError && selected && !canRead && (
        <PermissionDenied>
          Viewing an organization structure needs organization.structure.read
          in this organization.
        </PermissionDenied>
      )}

      {!organizationsLoading && !loadError && selected && canRead && (
        <>
          {notice && (
            <p className="notice" role="status">
              {notice}
            </p>
          )}
          <section className="card" aria-labelledby="structure-heading">
            <div className="organization-row">
              <div>
                <h2 id="structure-heading">Units</h2>
                <p className="muted">
                  Units describe the internal structure of this organization.
                  Organizational units do not grant StoryForge permissions.
                </p>
              </div>
              <div className="actions">
                <label className="checkbox-field small">
                  <input
                    type="checkbox"
                    checked={includeArchived}
                    onChange={(event) =>
                      setIncludeArchived(event.target.checked)
                    }
                  />
                  <span>Show archived units</span>
                </label>
                {canManage && (
                  <BusyButton
                    className="primary"
                    aria-label="Create unit"
                    onClick={() => openCreate(null)}
                  >
                    Create unit
                  </BusyButton>
                )}
              </div>
            </div>

            {treeError && (
              <ErrorNotice
                error={treeError}
                onRetry={() => void loadTree()}
                retryLabel="Reload units"
              />
            )}
            {treeLoading ? (
              <LoadingState label="Loading units…" />
            ) : displayedTree.length === 0 ? (
              <EmptyState>
                {canManage
                  ? 'No organizational units yet. Create a root unit to begin.'
                  : 'No organizational units are defined for this organization.'}
              </EmptyState>
            ) : (
              <OrganizationStructureTree
                nodes={displayedTree}
                canManage={canManage}
                selectedHistoryUnitId={historyUnit?.unitId ?? null}
                onHistory={(unit) => void loadHistory(unit.unitId, unit.name)}
                onCreateChild={(unit) => openCreate(unit.unitId)}
                onEdit={(unit) => {
                  setDialogError(null);
                  setDialogMode({ kind: 'edit', unit });
                }}
                onMove={(unit) => {
                  setDialogError(null);
                  setDialogMode({ kind: 'move', unit });
                }}
                onArchive={(unit) => {
                  setDialogError(null);
                  setDialogMode({ kind: 'archive', unit });
                }}
              />
            )}
          </section>

          {historyUnit && (
            <section className="card" aria-labelledby="unit-history-heading">
              <div className="organization-row">
                <h2 id="unit-history-heading">
                  Unit history: {historyUnit.name}
                </h2>
                <button
                  type="button"
                  onClick={() => {
                    setHistoryUnit(null);
                    setHistory([]);
                    setHistoryError(null);
                  }}
                >
                  Close history
                </button>
              </div>
              <p className="muted">
                Effective-dated snapshots of unit names, parentage and status.
              </p>
              {historyError && <ErrorNotice error={historyError} />}
              {historyLoading ? (
                <LoadingState label="Loading unit history…" />
              ) : history.length === 0 ? (
                <EmptyState>No history is recorded for this unit.</EmptyState>
              ) : (
                <ul
                  className="list"
                  aria-label={`History for ${historyUnit.name}`}
                >
                  {history.map((entry) => (
                    <li key={entry.historyId} className="list-item">
                      <strong>{entry.name}</strong>{' '}
                      <span className="badge">{entry.status}</span>
                      <p className="muted small">
                        {unitTypeLabel(entry.unitType)}
                        {entry.code ? ` · ${entry.code}` : ''}
                      </p>
                      <p className="muted small">
                        Valid {entry.validFrom} to{' '}
                        {entry.validTo ?? 'open-ended'} · Parent:{' '}
                        {parentUnitName(entry.parentUnitId)}
                      </p>
                      {entry.changeReason && (
                        <p className="muted small">
                          Reason: {entry.changeReason}
                        </p>
                      )}
                      <p className="muted small">
                        Changed by {entry.changedByPrincipalId}
                      </p>
                    </li>
                  ))}
                </ul>
              )}
            </section>
          )}

          {relationshipsError && <ErrorNotice error={relationshipsError} />}
          <OrganizationRelationshipsCard
            organizationId={organizationId}
            organizations={organizations}
            relationships={relationships}
            canManage={canManage}
            onRefresh={loadRelationships}
          />
        </>
      )}

      {dialogMode && (
        <OrganizationUnitDialog
          key={
            dialogMode.kind === 'create'
              ? `create:${dialogMode.parentUnitId ?? ''}`
              : `${dialogMode.kind}:${dialogMode.unit.unitId}`
          }
          mode={dialogMode}
          units={flatUnits}
          excludedParentIds={excludedParentIds}
          busy={dialogBusy}
          error={dialogError}
          onSubmit={(payload) => void submitDialog(payload)}
          onCancel={() => {
            if (!dialogBusy) {
              setDialogMode(null);
              setDialogError(null);
            }
          }}
        />
      )}
    </section>
  );
}

export default OrganizationStructurePage;
