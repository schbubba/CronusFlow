import type { ReportGeneration } from '../../api/client';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  type ErrorState,
} from '../shared/Feedback';
import { StatusBadge } from '../shared/StatusBadge';
import { when } from '../../lib/format';
import { permissionRequiredText } from '../../lib/permissions';
import { generationErrorText } from '../../lib/reporting';

export function GenerationDetail({
  detail,
  detailBusy,
  detailError,
  canGenerate,
  permissions,
  actionBusy,
  onAction,
  onSelectGeneration,
  onRetryDetail,
}: {
  detail: ReportGeneration;
  detailBusy: boolean;
  detailError: ErrorState | null;
  canGenerate: boolean;
  permissions: string[] | null;
  actionBusy: string | null;
  onAction: (kind: 'cancel' | 'refresh' | 'regenerate', job: ReportGeneration) => void;
  onSelectGeneration: (generationId: string) => void;
  onRetryDetail: () => void;
}) {
  const active = detail.state === 'queued' || detail.state === 'running';
  return (
    <section className="card report-generation-detail" aria-labelledby="report-generation-detail-heading">
      <h3 id="report-generation-detail-heading">
        Generation details · <code>{detail.generationId}</code>
      </h3>
      {detailBusy && <LoadingState label="Refreshing generation details…" />}
      {detailError && (
        <ErrorNotice
          title="Could not load generation details"
          error={detailError}
          onRetry={onRetryDetail}
        />
      )}
      <dl className="facts">
        <dt>State</dt>
        <dd>
          <StatusBadge status={detail.state} /> {detail.attempts}/
          {detail.maxAttempts} attempts
        </dd>
        <dt>Report</dt>
        <dd>
          {detail.reportKey} v{detail.definitionVersion}
        </dd>
        <dt>Template</dt>
        <dd>
          {detail.templateKey} v{detail.templateVersion}
        </dd>
        <dt>Format</dt>
        <dd>{detail.format}</dd>
        <dt>Renderer</dt>
        <dd>
          {detail.rendererId ?? '—'} {detail.rendererVersion ?? ''}
        </dd>
        <dt>Request kind</dt>
        <dd>{detail.requestKind}</dd>
        {detail.trigger && (
          <>
            <dt>Trigger</dt>
            <dd>
              {detail.trigger.triggerKind === 'operations_rule'
                ? 'Operations rule'
                : 'Workflow step'}{' '}
              · <code>{detail.trigger.triggerRecordId}</code>
            </dd>
            <dt>Trigger source</dt>
            <dd>
              {detail.trigger.sourceType} <code>{detail.trigger.sourceId}</code>
              {detail.trigger.sourceVersion
                ? ` v${detail.trigger.sourceVersion}`
                : ''}
              {detail.trigger.sourceLink && (
                <>
                  {' '}
                  · <a href={detail.trigger.sourceLink}>View source in owner</a>
                </>
              )}
            </dd>
            <dt>Recorded human authority</dt>
            <dd>
              {detail.trigger.authorityDisplayName ?? 'Recorded human'}{' '}
              <code>{detail.trigger.authorityUserId}</code>
            </dd>
            <dt>Triggered</dt>
            <dd>{when(detail.trigger.triggeredAt)}</dd>
          </>
        )}
        {detail.previousGenerationId && (
          <>
            <dt>Previous generation</dt>
            <dd>
              <button
                type="button"
                onClick={() => onSelectGeneration(detail.previousGenerationId!)}
              >
                View {detail.previousGenerationId}
              </button>
            </dd>
          </>
        )}
        {detail.outputArtifactId && (
          <>
            <dt>Output artifact</dt>
            <dd>
              {detail.outputArtifactId} v{detail.outputArtifactVersion}
            </dd>
          </>
        )}
        {detail.outputSha256 && (
          <>
            <dt>Output SHA-256</dt>
            <dd>
              <code>{detail.outputSha256}</code>
            </dd>
          </>
        )}
        {detail.errorCode && (
          <>
            <dt>Failure</dt>
            <dd>
              {generationErrorText(detail.errorCode)}{' '}
              <code>{detail.errorCode}</code>
            </dd>
          </>
        )}
        <dt>Snapshot retention</dt>
        <dd>
          {detail.snapshotExpired
            ? 'Expired; generation, provenance and local outputs are retained.'
            : detail.snapshotExpiresAt
              ? `Expires ${when(detail.snapshotExpiresAt)}`
              : 'No snapshot expiry recorded yet.'}
        </dd>
        <dt>Created</dt>
        <dd>{when(detail.createdAt)}</dd>
        <dt>Completed</dt>
        <dd>{detail.completedAt ? when(detail.completedAt) : '—'}</dd>
      </dl>
      {detail.state === 'completed' && detail.outputContentUrl && (
        <div className="actions">
          <a
            href={detail.outputContentUrl}
            download={`report-${detail.reportKey}-v${detail.definitionVersion}.${detail.format}`}
          >
            Download {detail.format.toUpperCase()}
          </a>
        </div>
      )}
      {canGenerate && (
        <div className="actions">
          <BusyButton
            busy={actionBusy === 'refresh'}
            busyLabel="Refreshing report…"
            disabled={detail.snapshotExpired}
            onClick={() => onAction('refresh', detail)}
          >
            Refresh generation
          </BusyButton>
          <BusyButton
            busy={actionBusy === 'regenerate'}
            busyLabel="Regenerating…"
            disabled={active}
            onClick={() => onAction('regenerate', detail)}
          >
            Regenerate from snapshot
          </BusyButton>
        </div>
      )}
      {!canGenerate && (
        <PermissionDenied>
          {permissionRequiredText(
            'Refreshing or regenerating reports',
            'reporting.generate',
            permissions,
          ) ?? 'Refreshing or regenerating reports need the reporting.generate permission.'}
        </PermissionDenied>
      )}
      <h4>Source lineage</h4>
      {detail.sources && detail.sources.length > 0 ? (
        <ul>
          {detail.sources.map((source) => (
            <li
              key={`${source.bindingId}:${source.sourceType}:${source.sourceId}:${source.sourceVersion}:${source.createdAt}`}
            >
              {source.sourceType} <code>{source.sourceId}</code>
              {source.sourceVersion ? ` v${source.sourceVersion}` : ''}
              {source.bindingId ? ` · binding ${source.bindingId}` : ''}
              {source.sourceHash ? (
                <>
                  {' '}
                  · hash <code>{source.sourceHash}</code>
                </>
              ) : null}
            </li>
          ))}
        </ul>
      ) : (
        <p className="muted small">
          No source references are recorded for this generation yet.
        </p>
      )}
    </section>
  );
}
