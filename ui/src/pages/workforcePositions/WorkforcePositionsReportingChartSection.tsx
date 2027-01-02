import { EmptyState, ErrorNotice } from '../../components/shared/Feedback';
import { humanLabel } from '../../components/workforce/shared';
import type { WorkforcePositionsModel } from './useWorkforcePositionsActions';

export function WorkforcePositionsReportingChartSection({
  model,
}: {
  model: WorkforcePositionsModel;
}) {
  const {
    reportingChartError,
    loadAll,
    reportingLines,
    positionReportingChart,
    describeReportee,
    describeManager,
    positionByCode,
  } = model;

  return (
    <section className="card" aria-labelledby="reporting-chart-heading">
      <h2 id="reporting-chart-heading">Reporting chart</h2>
      <p className="muted">
        Effective-dated reporting lines for members and agents.
      </p>
      {reportingChartError ? (
        <ErrorNotice
          error={reportingChartError}
          title="Could not load position reporting"
          onRetry={() => void loadAll()}
          retryLabel="Reload reporting chart"
        />
      ) : reportingLines.length === 0 &&
        positionReportingChart.length === 0 ? (
        <EmptyState>No reporting lines are recorded.</EmptyState>
      ) : (
        <ul className="reporting-chart" aria-label="Reporting chart">
          {reportingLines.map((line) => (
            <li key={line.reportingLineId}>
              <strong>{describeReportee(line)}</strong> reports to{' '}
              <strong>{describeManager(line)}</strong>
              <p className="muted small">
                {humanLabel(line.relationshipType)} ·{' '}
                {line.effectiveFrom} to{' '}
                {line.effectiveTo ?? 'open-ended'}
              </p>
            </li>
          ))}
          {positionReportingChart.map(
            ({ positionId, relationship }) => (
              <li
                key={`${relationship.positionReportingId}-${positionId}`}
              >
                <strong>{positionByCode(positionId)}</strong> reports
                to{' '}
                <strong>
                  {positionByCode(relationship.reportsToPositionId)}
                </strong>
                <p className="muted small">
                  Position reporting ·{' '}
                  {humanLabel(relationship.relationshipType)} ·{' '}
                  {relationship.effectiveFrom} to{' '}
                  {relationship.effectiveTo ?? 'open-ended'}
                </p>
              </li>
            ),
          )}
        </ul>
      )}
    </section>
  );
}
