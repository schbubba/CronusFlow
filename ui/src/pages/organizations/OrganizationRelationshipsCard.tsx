import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type FormEvent,
} from 'react';
import { api, type Organization, type OrganizationRelationship } from '../../api/client';
import {
  BusyButton,
  ErrorNotice,
  errorState,
  type ErrorState,
} from '../../components/shared/Feedback';
import { ConfirmDialog } from '../../components/shared/ConfirmDialog';
import { errorMessage } from '../../lib/format';
import {
  ORGANIZATION_RELATIONSHIP_TYPES,
  relationshipTypeLabel,
  todayDate,
} from '../../lib/organizationStructure';

export function useOrganizationRelationships(
  organizationId: string,
  canRead: boolean,
) {
  const [state, setState] = useState<{
    organizationId: string;
    relationships: OrganizationRelationship[];
    error: ErrorState | null;
  }>({ organizationId: '', relationships: [], error: null });
  const generation = useRef(0);

  const refresh = useCallback(async () => {
    const request = ++generation.current;
    if (!canRead || !organizationId) {
      setState({ organizationId, relationships: [], error: null });
      return;
    }
    setState((current) =>
      current.organizationId === organizationId
        ? { ...current, error: null }
        : { organizationId, relationships: [], error: null },
    );
    try {
      const result = await api.organizationRelationships(organizationId);
      if (request === generation.current) {
        setState({
          organizationId,
          relationships: result.relationships,
          error: null,
        });
      }
    } catch (cause) {
      if (request === generation.current) {
        setState({
          organizationId,
          relationships: [],
          error: errorState(cause),
        });
      }
    }
  }, [canRead, organizationId]);

  useEffect(() => {
    setState({ organizationId, relationships: [], error: null });
    void refresh();
    return () => {
      generation.current += 1;
    };
  }, [organizationId, canRead, refresh]);

  const matches = state.organizationId === organizationId;
  return {
    relationships: matches ? state.relationships : [],
    error: matches ? state.error : null,
    refresh,
  };
}

export function OrganizationRelationshipsSection({
  organizationId,
  organizations,
  canRead,
  canManage,
}: {
  organizationId: string;
  organizations: Organization[];
  canRead: boolean;
  canManage: boolean;
}) {
  const { relationships, error, refresh } = useOrganizationRelationships(
    organizationId,
    canRead,
  );

  if (!canRead) {
    return null;
  }

  return (
    <>
      {error && <ErrorNotice error={error} />}
      <OrganizationRelationshipsCard
        organizationId={organizationId}
        organizations={organizations}
        relationships={relationships}
        canManage={canManage}
        onRefresh={refresh}
      />
    </>
  );
}

export function OrganizationRelationshipsCard({
  organizationId,
  organizations,
  relationships,
  canManage,
  onRefresh,
}: {
  organizationId: string;
  organizations: Organization[];
  relationships: OrganizationRelationship[];
  canManage: boolean;
  onRefresh: () => Promise<void>;
}) {
  const [targetOrganizationId, setTargetOrganizationId] = useState('');
  const [relationshipType, setRelationshipType] = useState('partner');
  const [effectiveFrom, setEffectiveFrom] = useState(todayDate());
  const [effectiveTo, setEffectiveTo] = useState('');
  const [notes, setNotes] = useState('');
  const [createBusy, setCreateBusy] = useState(false);
  const [createError, setCreateError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [ending, setEnding] = useState<OrganizationRelationship | null>(null);
  const [endDate, setEndDate] = useState(todayDate());
  const [endBusy, setEndBusy] = useState(false);
  const [endError, setEndError] = useState<string | null>(null);

  const targetOptions = organizations.filter(
    (item) => item.organizationId !== organizationId,
  );
  const targetName = (id: string) =>
    organizations.find((item) => item.organizationId === id)?.name ?? id;

  const createRelationship = async (event: FormEvent) => {
    event.preventDefault();
    setCreateError(null);
    setNotice(null);
    if (!targetOrganizationId) {
      setCreateError('Choose a target organization.');
      return;
    }
    setCreateBusy(true);
    try {
      await api.createOrganizationRelationship(organizationId, {
        targetOrganizationId,
        relationshipType,
        effectiveFrom,
        effectiveTo: effectiveTo.trim() ? effectiveTo : null,
        notes: notes.trim() ? notes.trim() : null,
      });
      setTargetOrganizationId('');
      setEffectiveFrom(todayDate());
      setEffectiveTo('');
      setNotes('');
      await onRefresh();
      setNotice('Relationship added.');
    } catch (cause) {
      setCreateError(errorMessage(cause));
    } finally {
      setCreateBusy(false);
    }
  };

  const confirmEnd = async () => {
    if (ending === null) {
      return;
    }
    setEndError(null);
    setEndBusy(true);
    try {
      await api.endOrganizationRelationship(
        organizationId,
        ending.relationshipId,
        { effectiveTo: endDate || undefined, rowVersion: ending.rowVersion },
      );
      setEnding(null);
      await onRefresh();
      setNotice('Relationship ended.');
    } catch (cause) {
      setEndError(errorMessage(cause));
    } finally {
      setEndBusy(false);
    }
  };

  return (
    <section className="card" aria-labelledby="relationships-heading">
      <h2 id="relationships-heading">Organization relationships</h2>
      <p className="muted">
        Relationships record business links between separate organizations.
        They do not grant access, roles, membership or permissions, and are
        separate from the organization hierarchy.
      </p>
      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}
      {relationships.length === 0 ? (
        <p className="muted">No organization relationships are recorded.</p>
      ) : (
        <ul className="list" aria-label="Organization relationships">
          {relationships.map((relationship) => {
            const name = targetName(relationship.targetOrganizationId);
            return (
              <li key={relationship.relationshipId} className="list-item">
                <div className="organization-row">
                  <div>
                    <strong>{name}</strong>{' '}
                    <span className="muted">
                      ({relationship.targetOrganizationId})
                    </span>
                    <p className="muted small">
                      {relationshipTypeLabel(relationship.relationshipType)} ·{' '}
                      {relationship.status}
                    </p>
                    <p className="muted small">
                      Effective {relationship.effectiveFrom}
                      {relationship.effectiveTo
                        ? ` to ${relationship.effectiveTo}`
                        : ' — open-ended'}
                    </p>
                    {relationship.notes && (
                      <p className="muted small">{relationship.notes}</p>
                    )}
                  </div>
                  {canManage && relationship.status === 'active' && (
                    <div className="actions">
                      <button
                        type="button"
                        aria-label={`End relationship with ${name}`}
                        onClick={() => {
                          setEnding(relationship);
                          setEndDate(todayDate());
                          setEndError(null);
                        }}
                      >
                        End relationship
                      </button>
                    </div>
                  )}
                </div>
              </li>
            );
          })}
        </ul>
      )}
      {canManage && (
        <form
          className="structure-relationship-form"
          aria-label="Add organization relationship"
          onSubmit={(event) => void createRelationship(event)}
        >
          <h3>Add relationship</h3>
          <label className="field">
            <span>Target organization</span>
            <select
              value={targetOrganizationId}
              disabled={createBusy}
              onChange={(event) => setTargetOrganizationId(event.target.value)}
            >
              <option value="">Select an organization</option>
              {targetOptions.map((organization) => (
                <option
                  key={organization.organizationId}
                  value={organization.organizationId}
                >
                  {organization.name}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Relationship type</span>
            <select
              value={relationshipType}
              disabled={createBusy}
              onChange={(event) => setRelationshipType(event.target.value)}
            >
              {ORGANIZATION_RELATIONSHIP_TYPES.map((item) => (
                <option key={item.value} value={item.value}>
                  {item.label}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Start date</span>
            <input
              type="date"
              required
              value={effectiveFrom}
              disabled={createBusy}
              onChange={(event) => setEffectiveFrom(event.target.value)}
            />
          </label>
          <label className="field">
            <span>End date (optional)</span>
            <input
              type="date"
              value={effectiveTo}
              disabled={createBusy}
              onChange={(event) => setEffectiveTo(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Notes</span>
            <textarea
              rows={2}
              maxLength={500}
              value={notes}
              disabled={createBusy}
              onChange={(event) => setNotes(event.target.value)}
            />
          </label>
          {createError && (
            <p className="field-error" role="alert">
              {createError}
            </p>
          )}
          <div className="actions">
            <BusyButton
              type="submit"
              className="primary"
              busy={createBusy}
              busyLabel="Adding…"
            >
              Add relationship
            </BusyButton>
          </div>
        </form>
      )}
      <ConfirmDialog
        open={ending !== null}
        title={
          ending
            ? `End relationship with ${targetName(ending.targetOrganizationId)}?`
            : 'End relationship?'
        }
        confirmLabel="End relationship"
        busyLabel="Ending…"
        danger
        busy={endBusy}
        onConfirm={() => void confirmEnd()}
        onCancel={() => {
          if (!endBusy) {
            setEnding(null);
            setEndError(null);
          }
        }}
      >
        <p>
          This marks the relationship as ended. It does not change access,
          membership or permissions for either organization.
        </p>
        <label className="field">
          <span>End date</span>
          <input
            type="date"
            required
            value={endDate}
            disabled={endBusy}
            onChange={(event) => setEndDate(event.target.value)}
          />
        </label>
        {endError && (
          <p className="field-error" role="alert">
            {endError}
          </p>
        )}
      </ConfirmDialog>
    </section>
  );
}
