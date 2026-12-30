import type { ReportTrigger } from '../../api/client';
import { when } from '../../lib/format';
import {
  generationErrorText,
  reportFormatLabels,
} from '../../lib/reporting';
import { StatusBadge } from '../shared/StatusBadge';
import {
  sourceTypeLabels,
  triggerKindLabels,
} from './reportTriggerLabels';

export function ReportTriggersTable({
  triggers,
  selectedId,
  onSelect,
}: {
  triggers: ReportTrigger[];
  selectedId: string | null;
  onSelect: (triggerRecordId: string) => void;
}) {
  return (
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
                      onClick={() => onSelect(trigger.triggerRecordId)}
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
  );
}
