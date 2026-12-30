import { useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import {
  operationsApi,
  type OperationsTimelineEntry,
} from '../api/operationsApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../hooks/useAsyncLoad';
import {
  OperationDetailCommitmentSection,
  useOperationCommitment,
} from '../components/operations/OperationDetailCommitment';
import { OperationDetailRecordsSection } from '../components/operations/OperationDetailRecords';
import {
  ArtifactEvidenceList,
  LinkedRunList,
  OperationsNav,
  TimelineList,
  displayValue,
  fieldEntries,
  formatDateTime,
} from '../components/operations/shared';

export function OperationDetailPage() {
  const { operationId = '' } = useParams();
  return (
    <SessionPermissionsBoundary>
      <OperationDetailContent key={operationId} operationId={operationId} />
    </SessionPermissionsBoundary>
  );
}

function OperationDetailContent({ operationId }: { operationId: string }) {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canWrite = can('operations.write');
  const [searchParams] = useSearchParams();
  const selectedCommitmentId = searchParams.get('commitment') ?? '';
  const load = () =>
    Promise.all([
      operationsApi.operation(operationId),
      operationsApi.operationRecords(operationId),
      operationsApi.operationLinks(operationId),
      operationsApi.operationTimeline(operationId),
      operationsApi.recordTypes(),
      operationsApi.operationRuns(operationId),
      operationsApi.operationEvidence(operationId),
    ]).then(([operation, records, links, timeline, recordTypes, runs, evidence]) => ({
      operation,
      records: records.items,
      links: links.items,
      timeline: timeline.items,
      nextCursor: timeline.nextCursor ?? null,
      recordTypes: recordTypes.items,
      runs: runs.items,
      runRequests: runs.requests,
      evidence: evidence.items,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const { commitment, commitmentError } = useOperationCommitment({
    operationId,
    selectedCommitmentId,
    canRead,
    ready: data !== null,
  });
  const [extraTimeline, setExtraTimeline] = useState<OperationsTimelineEntry[]>([]);
  const [cursor, setCursor] = useState<string | null | undefined>(undefined);
  const [loadingMore, setLoadingMore] = useState(false);
  const [timelineError, setTimelineError] = useState<string | null>(null);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Operation" back={{ to: '/operations', label: 'Operations' }} />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing an operation',
            'operations.read',
            permissions,
          ) ?? 'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const timeline = data
    ? [...data.timeline, ...extraTimeline]
    : extraTimeline;
  const nextCursor = cursor === undefined ? (data?.nextCursor ?? null) : cursor;
  const loadMore = async () => {
    if (!nextCursor) {
      return;
    }
    setTimelineError(null);
    setLoadingMore(true);
    try {
      const page = await operationsApi.operationTimeline(operationId, nextCursor);
      setExtraTimeline((current) => [...current, ...page.items]);
      setCursor(page.nextCursor ?? null);
    } catch (cause) {
      setTimelineError(
        cause instanceof Error ? cause.message : 'Could not load timeline.',
      );
    } finally {
      setLoadingMore(false);
    }
  };

  return (
    <>
      <PageHeader
        title={data?.operation.title ?? 'Operation'}
        description={
          data
            ? `${data.operation.operationTypeKey} v${data.operation.operationTypeVersion}`
            : undefined
        }
        back={{ to: '/operations', label: 'Operations' }}
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading operation…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load operation"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          {selectedCommitmentId && (
            <OperationDetailCommitmentSection
              selectedCommitmentId={selectedCommitmentId}
              commitment={commitment}
              commitmentError={commitmentError}
            />
          )}
          <section className="card" aria-labelledby="operation-fields-heading">
            <h2 id="operation-fields-heading">Details</h2>
            <p>
              State: <span className="badge">{data.operation.state}</span> ·
              Priority: {data.operation.priority} · Updated:{' '}
              {formatDateTime(data.operation.updatedAt)}
            </p>
            {data.operation.description && <p>{data.operation.description}</p>}
            <h3>Fields</h3>
            {fieldEntries(data.operation.fields).length === 0 ? (
              <EmptyState>This operation has no fields.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Field</th>
                      <th>Value</th>
                    </tr>
                  </thead>
                  <tbody>
                    {fieldEntries(data.operation.fields).map(([key, value]) => (
                      <tr key={key}>
                        <td>{key}</td>
                        <td>{displayValue(value)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>

          <section className="card" aria-labelledby="operation-links-heading">
            <h2 id="operation-links-heading">Links</h2>
            {data.links.length === 0 ? (
              <EmptyState>No external links yet.</EmptyState>
            ) : (
              <ul>
                {data.links.map((link) => (
                  <li key={link.linkId}>
                    {link.relation}:{' '}
                    {link.targetType === 'project' ? (
                      <Link to={`/projects/${encodeURIComponent(link.targetId)}`}>
                        {link.targetType} {link.targetId}
                      </Link>
                    ) : link.targetType === 'run' ? (
                      <Link to={`/runs/${encodeURIComponent(link.targetId)}`}>
                        {link.targetType} {link.targetId}
                      </Link>
                    ) : (
                      <span>
                        {link.targetType} {link.targetId}
                      </span>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="card" aria-labelledby="operation-runs-heading">
            <h2 id="operation-runs-heading">Linked runs</h2>
            <LinkedRunList
              runs={data.runs}
              requests={data.runRequests}
            />
          </section>

          <section className="card" aria-labelledby="operation-evidence-heading">
            <h2 id="operation-evidence-heading">Artifact evidence</h2>
            <ArtifactEvidenceList items={data.evidence} />
          </section>

          <OperationDetailRecordsSection
            operationId={operationId}
            records={data.records}
            initialRecordTypes={data.recordTypes}
            canRead={canRead}
            canWrite={canWrite}
            onRecordAdded={reload}
          />

          <section className="card" aria-labelledby="operation-timeline-heading">
            <h2 id="operation-timeline-heading">Timeline</h2>
            {timelineError && (
              <ErrorNotice message={timelineError} title="Could not load timeline" />
            )}
            <TimelineList
              entries={timeline}
              nextCursor={nextCursor}
              onLoadMore={() => void loadMore()}
              loadingMore={loadingMore}
            />
          </section>
        </div>
      )}
    </>
  );
}
