import { useEffect, useRef, useState } from 'react';
import {
  api,
  type ReportTrigger,
} from '../../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../Feedback';
import { StatusBadge } from '../StatusBadge';
import { when } from '../../lib/format';
import { permissionRequiredText } from '../../lib/permissions';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import { useAsyncLoad } from '../../lib/useAsyncLoad';
import {
  generationErrorText,
  reportFormatLabels,
  reportGenerationStateLabels,
} from '../../lib/reporting';

type TriggerScope =
  | { kind: 'organization'; organizationId: string }
  | { kind: 'project'; projectId: string };

const triggerKindLabels: Record<string, string> = {
  operations_rule: 'Operations rule trigger',
  workflow_step: 'Workflow step trigger',
};

const sourceTypeLabels: Record<string, string> = {
  operations_rule: 'Operations rule',
  workflow_run: 'Workflow run',
};

const cancelReasonLabels: Record<string, string> = {
  user_request: 'User request',
  authority_changed: 'Reporting authority changed',
  duplicate_trigger: 'Duplicate trigger',
  workflow_cancelled: 'Workflow cancelled',
  operator_maintenance: 'Operator maintenance',
};

function scopeKey(scope: TriggerScope) {
  return scope.kind === 'organization'
    ? `organization:${scope.organizationId}`
    : `project:${scope.projectId}`;
}

export function ReportTriggersPanel({
  scope,
  refreshToken = 0,
}: {
  scope: TriggerScope;
  refreshToken?: number;
}) {
  const { permissions, can } = useSessionPermissions();
  const canRead = can('reporting.read', 'read');
  const canGenerate = can('reporting.generate', 'run');
  const key = scopeKey(scope);
  const [reportKey, setReportKey] = useState('');
  const [triggerKind, setTriggerKind] = useState('');
  const [state, setState] = useState('');
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [detail, setDetail] = useState<ReportTrigger | null>(null);
  const [detailBusy, setDetailBusy] = useState(false);
  const [detailError, setDetailError] = useState<ErrorState | null>(null);
  const [detailToken, setDetailToken] = useState(0);
  const [actionBusy, setActionBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionStatus, setActionStatus] = useState<string | null>(null);
  const [cancelReason, setCancelReason] = useState('user_request');
  const alive = useRef(true);
  const previousKey = useRef('');
  const filters = {
    reportKey: reportKey.trim() || undefined,
    triggerKind: triggerKind || undefined,
    state: state || undefined,
    limit: 50,
  };
  const filterKey = `${key}:${filters.reportKey ?? ''}:${filters.triggerKind ?? ''}:${filters.state ?? ''}`;
  const load = () =>
    scope.kind === 'organization'
      ? api.organizationReportTriggers(scope.organizationId, filters)
      : api.projectReportTriggers(scope.projectId, filters);
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const reloadRef = useRef(reload);
  reloadRef.current = reload;
  const triggers = data ?? [];
  const selectedRow = triggers.find(
    (trigger) => trigger.triggerRecordId === selectedId,
  );
  const selectedUpdatedAt = selectedRow?.createdAt;

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    const combined = `${filterKey}:${refreshToken}`;
    if (previousKey.current && previousKey.current !== combined) {
      setSelectedId(null);
      setDetail(null);
      setDetailError(null);
      setActionError(null);
      setActionStatus(null);
      reloadRef.current();
    }
    previousKey.current = combined;
  }, [filterKey, refreshToken]);

  useEffect(() => {
    if (!selectedId || !canRead) {
      setDetail(null);
      setDetailError(null);
      return;
    }
    let active = true;
    setDetailBusy(true);
    setDetailError(null);
    const request =
      scope.kind === 'organization'
        ? api.organizationReportTrigger(scope.organizationId, selectedId)
        : api.projectReportTrigger(scope.projectId, selectedId);
    request
      .then((result) => {
        if (active) {
          setDetail(result);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setDetailError(errorState(cause));
        }
      })
      .finally(() => {
        if (active) {
          setDetailBusy(false);
        }
      });
    return () => {
      active = false;
    };
    // key covers scope; selectedUpdatedAt refreshes detail when the list refreshes.
  }, [canRead, detailToken, key, selectedId, selectedUpdatedAt]);

  if (!canRead) {
    return (
      <PermissionDenied>
        {permissionRequiredText(
          'Viewing report trigger history',
          'reporting.read',
          permissions,
        ) ?? 'Viewing report trigger history needs the reporting.read permission.'}
      </PermissionDenied>
    );
  }

  const cancelTrigger = async (trigger: ReportTrigger) => {
    if (!canGenerate || actionBusy) {
      return;
    }
    setActionBusy('cancel');
    setActionError(null);
    setActionStatus(null);
    try {
      const cancelled =
        scope.kind === 'organization'
          ? await api.cancelOrganizationGeneration(
              scope.organizationId,
              trigger.generationId,
              cancelReason,
            )
          : await api.cancelProjectGeneration(
              scope.projectId,
              trigger.generationId,
              cancelReason,
            );
      if (!alive.current) {
        return;
      }
      setActionStatus(
        cancelled.state === 'cancelled'
          ? `Cancelled report job ${cancelled.generationId}.`
          : `Cancellation requested for report job ${cancelled.generationId}.`,
      );
      setDetailToken((value) => value + 1);
      reloadRef.current();
    } catch (cause) {
      if (alive.current) {
        setActionError(
          errorState(cause, () => {
            setActionError(null);
            setDetailToken((value) => value + 1);
            reloadRef.current();
          }),
        );
      }
    } finally {
      if (alive.current) {
        setActionBusy(null);
      }
    }
  };

  const shownDetail =
    detail?.triggerRecordId === selectedId ? detail : selectedRow ?? null;

  return (
    <div className="report-triggers-panel">
      <div className="actions report-trigger-filters">
        <label className="field">
          <span>Report key</span>
          <input
            type="search"
            value={reportKey}
            placeholder="Filter by report key"
            onChange={(event) => setReportKey(event.target.value)}
          />
        </label>
        <label className="field">
          <span>Trigger source</span>
          <select
            value={triggerKind}
            onChange={(event) => setTriggerKind(event.target.value)}
          >
            <option value="">All sources</option>
            <option value="operations_rule">Operations rule</option>
            <option value="workflow_step">Workflow step</option>
          </select>
        </label>
        <label className="field">
          <span>Trigger state</span>
          <select
            value={state}
            onChange={(event) => setState(event.target.value)}
          >
            <option value="">All states</option>
            {Object.entries(reportGenerationStateLabels).map(([value, label]) => (
              <option key={value} value={value}>
                {label}
              </option>
            ))}
          </select>
        </label>
        <BusyButton
          busy={busy && triggers.length > 0}
          busyLabel="Refreshing…"
          onClick={() => reloadRef.current()}
        >
          Refresh triggers
        </BusyButton>
      </div>
      {busy && triggers.length === 0 && (
        <LoadingState label="Loading report triggers…" />
      )}
      {error && (
        <ErrorNotice
          title="Could not load report triggers"
          error={error}
          onRetry={() => reloadRef.current()}
        />
      )}
      {actionError && (
        <ErrorNotice title="Report trigger action failed" error={actionError} />
      )}
      {actionStatus && (
        <p className="notice notice-success" role="status">
          {actionStatus}
        </p>
      )}
      {triggers.length === 0 && !busy && !error ? (
        <EmptyState>No report triggers match the selected filters.</EmptyState>
      ) : triggers.length > 0 ? (
        <div
          className="table-wrap"
          role="region"
          aria-label="Report trigger history"
          tabIndex={0}
        >
          <table className="table">
            <caption>Report trigger history, newest first</caption>
            <thead>
              <tr>
                <th scope="col">Trigger</th>
                <th scope="col">Source</th>
                <th scope="col">Report</th>
                <th scope="col">State</th>
                <th scope="col">Recorded human authority</th>
                <th scope="col">Triggered</th>
                <th scope="col">Local output</th>
                <th scope="col">Actions</th>
              </tr>
            </thead>
            <tbody>
              {triggers.map((trigger) => {
                const active =
                  trigger.state === 'queued' || trigger.state === 'running';
                const isSelected = trigger.triggerRecordId === selectedId;
                return (
                  <tr
                    key={trigger.triggerRecordId}
                    aria-selected={isSelected}
                  >
                    <th scope="row">
                      <code>{trigger.triggerRecordId}</code>
                      <br />
                      <span className="muted small">
                        {triggerKindLabels[trigger.triggerKind] ??
                          trigger.triggerKind}
                      </span>
                    </th>
                    <td>
                      {sourceTypeLabels[trigger.sourceType] ??
                        trigger.sourceType}
                      <br />
                      <span className="muted small">
                        <code>{trigger.sourceId}</code>
                        {trigger.sourceVersion
                          ? ` v${trigger.sourceVersion}`
                          : ''}
                      </span>
                      {trigger.sourceLink && (
                        <div>
                          <a href={trigger.sourceLink}>
                            View{' '}
                            {sourceTypeLabels[trigger.sourceType]?.toLowerCase() ??
                              'source'}
                          </a>
                        </div>
                      )}
                    </td>
                    <td>
                      {trigger.reportKey} v{trigger.definitionVersion}
                      <br />
                      <span className="muted small">
                        template {trigger.templateKey} v
                        {trigger.templateVersion} ·{' '}
                        {reportFormatLabels[trigger.format] ?? trigger.format}
                      </span>
                    </td>
                    <td>
                      <StatusBadge status={trigger.state} />
                      {active && (
                        <span className="muted small">
                          {' '}
                          attempt {trigger.attempts}/{trigger.maxAttempts}
                        </span>
                      )}
                      {trigger.cancellationRequested && (
                        <span className="muted small"> · cancel requested</span>
                      )}
                      {trigger.errorCode && (
                        <div className="small" role="status">
                          {generationErrorText(trigger.errorCode)}{' '}
                          <code>{trigger.errorCode}</code>
                        </div>
                      )}
                    </td>
                    <td>
                      {trigger.authorityDisplayName ?? 'Recorded human'}
                      <br />
                      <span className="muted small">
                        <code>{trigger.authorityUserId}</code>
                      </span>
                    </td>
                    <td>{when(trigger.triggeredAt)}</td>
                    <td>
                      {trigger.outputAvailable ? (
                        trigger.outputContentUrl ? (
                          <a
                            href={trigger.outputContentUrl}
                            download={`report-${trigger.reportKey}-v${trigger.definitionVersion}.${trigger.format}`}
                          >
                            Download {trigger.format.toUpperCase()}
                          </a>
                        ) : (
                          'Available'
                        )
                      ) : (
                        <span className="muted small">Not available</span>
                      )}
                      <br />
                      <span className="muted small">
                        {trigger.snapshotExpired
                          ? 'Snapshot expired'
                          : trigger.snapshotExpiresAt
                            ? `Snapshot retained until ${when(trigger.snapshotExpiresAt)}`
                            : 'Snapshot retention pending'}
                      </span>
                    </td>
                    <td>
                      <div className="actions">
                        <button
                          type="button"
                          onClick={() => {
                            setSelectedId(trigger.triggerRecordId);
                            setActionError(null);
                            setActionStatus(null);
                          }}
                        >
                          View trigger details
                        </button>
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ) : null}

      {shownDetail && (
        <section
          className="card report-trigger-detail"
          aria-labelledby="report-trigger-detail-heading"
        >
          <h3 id="report-trigger-detail-heading">
            Trigger details · <code>{shownDetail.triggerRecordId}</code>
          </h3>
          {detailBusy && (
            <LoadingState label="Refreshing trigger details…" />
          )}
          {detailError && (
            <ErrorNotice
              title="Could not load trigger details"
              error={detailError}
              onRetry={() => setDetailToken((value) => value + 1)}
            />
          )}
          <dl className="facts">
            <dt>Trigger key</dt>
            <dd>
              <code>{shownDetail.triggerKey}</code>
            </dd>
            <dt>Trigger source</dt>
            <dd>
              {triggerKindLabels[shownDetail.triggerKind] ??
                shownDetail.triggerKind}
            </dd>
            <dt>Source reference</dt>
            <dd>
              {sourceTypeLabels[shownDetail.sourceType] ??
                shownDetail.sourceType}{' '}
              <code>{shownDetail.sourceId}</code>
              {shownDetail.sourceVersion
                ? ` v${shownDetail.sourceVersion}`
                : ''}
              {shownDetail.sourceActionIndex !== null &&
              shownDetail.sourceActionIndex !== undefined
                ? ` · action ${shownDetail.sourceActionIndex}`
                : ''}
              {shownDetail.sourceLink && (
                <>
                  {' '}
                  · <a href={shownDetail.sourceLink}>View source in owner</a>
                </>
              )}
            </dd>
            <dt>Recorded human authority</dt>
            <dd>
              {shownDetail.authorityDisplayName ?? 'Recorded human'}{' '}
              <code>{shownDetail.authorityUserId}</code>
            </dd>
            <dt>Triggered</dt>
            <dd>{when(shownDetail.triggeredAt)}</dd>
            <dt>Report</dt>
            <dd>
              {shownDetail.reportKey} v{shownDetail.definitionVersion} ·{' '}
              {shownDetail.templateKey} v{shownDetail.templateVersion} ·{' '}
              {reportFormatLabels[shownDetail.format] ?? shownDetail.format}
            </dd>
            <dt>Generation</dt>
            <dd>
              <code>{shownDetail.generationId}</code>
            </dd>
            <dt>State</dt>
            <dd>
              <StatusBadge status={shownDetail.state} />{' '}
              {shownDetail.attempts}/{shownDetail.maxAttempts} attempts
              {shownDetail.cancellationRequested ? ' · cancel requested' : ''}
            </dd>
            {shownDetail.errorCode && (
              <>
                <dt>Failure</dt>
                <dd>
                  {generationErrorText(shownDetail.errorCode)}{' '}
                  <code>{shownDetail.errorCode}</code>
                </dd>
              </>
            )}
            <dt>Retention</dt>
            <dd>
              {shownDetail.snapshotExpired
                ? 'Snapshot expired; generation, provenance and local outputs are retained.'
                : shownDetail.snapshotExpiresAt
                  ? `Snapshot bytes expire ${when(shownDetail.snapshotExpiresAt)}. Generation, provenance and local outputs are retained.`
                  : 'Snapshot retention follows the reporting retention policy.'}
            </dd>
            <dt>Local output</dt>
            <dd>
              {shownDetail.outputAvailable
                ? 'Available for local authenticated download.'
                : 'Not available yet.'}
            </dd>
          </dl>
          {shownDetail.outputAvailable && shownDetail.outputContentUrl && (
            <div className="actions">
              <a
                href={shownDetail.outputContentUrl}
                download={`report-${shownDetail.reportKey}-v${shownDetail.definitionVersion}.${shownDetail.format}`}
              >
                Download {shownDetail.format.toUpperCase()}
              </a>
            </div>
          )}
          {(shownDetail.state === 'queued' ||
            shownDetail.state === 'running') &&
            (canGenerate ? (
              <div className="actions report-trigger-cancel">
                <label className="field">
                  <span>Cancellation reason</span>
                  <select
                    value={cancelReason}
                    disabled={actionBusy !== null}
                    onChange={(event) => setCancelReason(event.target.value)}
                  >
                    {Object.entries(cancelReasonLabels).map(
                      ([value, label]) => (
                        <option key={value} value={value}>
                          {label}
                        </option>
                      ),
                    )}
                  </select>
                </label>
                <BusyButton
                  busy={actionBusy === 'cancel'}
                  busyLabel="Cancelling…"
                  onClick={() => void cancelTrigger(shownDetail)}
                >
                  Cancel report job
                </BusyButton>
              </div>
            ) : (
              <p className="muted small">
                {permissionRequiredText(
                  'Cancelling report jobs',
                  'reporting.generate',
                  permissions,
                ) ?? 'Cancelling report jobs needs the reporting.generate permission.'}
              </p>
            ))}
        </section>
      )}
    </div>
  );
}
