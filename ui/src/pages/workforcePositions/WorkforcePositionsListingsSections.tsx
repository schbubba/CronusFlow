import { BusyButton, EmptyState } from '../../components/shared/Feedback';
import { humanLabel } from '../../components/workforce/shared';
import type { WorkforcePositionsModel } from './useWorkforcePositionsActions';

export function WorkforcePositionsListingsSections({
  model,
}: {
  model: WorkforcePositionsModel;
}) {
  const {
    canManage,
    positions,
    units,
    selectedJobDefinitionId,
    setSelectedJobDefinitionId,
    capacityPositions,
    activeVersions,
    selectedJobVersionId,
    setSelectedJobVersionId,
    positionUnitId,
    setPositionUnitId,
    positionCode,
    setPositionCode,
    positionTitleOverride,
    setPositionTitleOverride,
    positionHeadcount,
    setPositionHeadcount,
    positionEffectiveFrom,
    setPositionEffectiveFrom,
    createPosition,
    busy,
    selectedPositionId,
    setSelectedPositionId,
    unitName,
    vacancies,
    vacancyAsOf,
    setVacancyAsOf,
    applyVacancyDate,
    loading,
    positionByCode,
  } = model;

  return (
    <>
      <section className="card" aria-labelledby="positions-heading">
        <h2 id="positions-heading">Positions</h2>
        <p className="muted">
          Staffed positions are assigned to organizational units with
          effective-dated assignments.
        </p>
        {canManage && (
          <form
            className="form-grid"
            aria-label="Create position"
            onSubmit={(event) => void createPosition(event)}
          >
            {units.length > 0 ? (
              <label className="field">
                <span>Unit</span>
                <select
                  required
                  value={positionUnitId}
                  onChange={(event) =>
                    setPositionUnitId(event.target.value)
                  }
                >
                  <option value="">Select a unit</option>
                  {units
                    .filter((unit) => unit.status === 'active')
                    .map((unit) => (
                      <option key={unit.unitId} value={unit.unitId}>
                        {unit.name}
                      </option>
                    ))}
                </select>
              </label>
            ) : (
              <label className="field">
                <span>Unit ID</span>
                <input
                  required
                  value={positionUnitId}
                  onChange={(event) =>
                    setPositionUnitId(event.target.value)
                  }
                />
              </label>
            )}
            <label className="field">
              <span>Position job definition</span>
              <select
                required
                value={selectedJobDefinitionId}
                onChange={(event) =>
                  setSelectedJobDefinitionId(event.target.value)
                }
              >
                <option value="">Select a job definition</option>
                {capacityPositions.map((definition) => (
                  <option
                    key={definition.jobDefinitionId}
                    value={definition.jobDefinitionId}
                  >
                    {definition.code}
                  </option>
                ))}
              </select>
            </label>
            <label className="field">
              <span>Position job version</span>
              <select
                required
                value={selectedJobVersionId}
                onChange={(event) =>
                  setSelectedJobVersionId(event.target.value)
                }
              >
                <option value="">Select an active version</option>
                {activeVersions.map((version) => (
                  <option
                    key={version.jobVersionId}
                    value={version.jobVersionId}
                  >
                    v{version.versionNo} — {version.title}
                  </option>
                ))}
              </select>
            </label>
            <label className="field">
              <span>Position code</span>
              <input
                required
                value={positionCode}
                onChange={(event) =>
                  setPositionCode(event.target.value)
                }
              />
            </label>
            <label className="field">
              <span>Position title override</span>
              <input
                value={positionTitleOverride}
                onChange={(event) =>
                  setPositionTitleOverride(event.target.value)
                }
              />
            </label>
            <label className="field">
              <span>Headcount</span>
              <input
                required
                type="number"
                min="1"
                value={positionHeadcount}
                onChange={(event) =>
                  setPositionHeadcount(event.target.value)
                }
              />
            </label>
            <label className="field">
              <span>Position effective from</span>
              <input
                required
                type="date"
                value={positionEffectiveFrom}
                onChange={(event) =>
                  setPositionEffectiveFrom(event.target.value)
                }
              />
            </label>
            <div className="actions">
              <BusyButton busy={busy} type="submit">
                Create position
              </BusyButton>
            </div>
          </form>
        )}

        {positions.length === 0 ? (
          <EmptyState>No positions are recorded.</EmptyState>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th scope="col">Code</th>
                  <th scope="col">Title</th>
                  <th scope="col">Unit</th>
                  <th scope="col">Headcount</th>
                  <th scope="col">Status</th>
                  <th scope="col">Effective</th>
                  <th scope="col">Actions</th>
                </tr>
              </thead>
              <tbody>
                {positions.map((position) => (
                  <tr key={position.positionId}>
                    <th scope="row">
                      <code>{position.code}</code>
                    </th>
                    <td>{position.titleOverride ?? '—'}</td>
                    <td>{unitName(position.unitId)}</td>
                    <td>{position.headcount}</td>
                    <td>
                      <span className="badge">
                        {humanLabel(position.status)}
                      </span>
                    </td>
                    <td>
                      {position.effectiveFrom} to{' '}
                      {position.effectiveTo ?? 'open-ended'}
                    </td>
                    <td>
                      <button
                        type="button"
                        aria-label={`Details for position ${position.code}`}
                        aria-pressed={
                          position.positionId === selectedPositionId
                        }
                        onClick={() =>
                          setSelectedPositionId(position.positionId)
                        }
                      >
                        Details
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="card" aria-labelledby="vacancies-heading">
        <div className="organization-row">
          <div>
            <h2 id="vacancies-heading">Vacancies</h2>
            <p className="muted">
              Effective-dated headcount coverage for each position.
            </p>
          </div>
          <form
            className="actions"
            aria-label="Filter vacancies by date"
            onSubmit={(event) => void applyVacancyDate(event)}
          >
            <label className="field inline">
              <span>Vacancy as-of date</span>
              <input
                type="date"
                value={vacancyAsOf}
                onChange={(event) =>
                  setVacancyAsOf(event.target.value)
                }
              />
            </label>
            <BusyButton busy={loading} type="submit">
              Check vacancies
            </BusyButton>
          </form>
        </div>
        {vacancies.length === 0 ? (
          <EmptyState>No vacancy records for this date.</EmptyState>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th scope="col">Position</th>
                  <th scope="col">As of</th>
                  <th scope="col">Headcount</th>
                  <th scope="col">Covering</th>
                  <th scope="col">Vacant</th>
                </tr>
              </thead>
              <tbody>
                {vacancies.map((vacancy) => (
                  <tr key={vacancy.positionId}>
                    <th scope="row">
                      {positionByCode(vacancy.positionId)}
                    </th>
                    <td>{vacancy.asOfDate}</td>
                    <td>{vacancy.headcount}</td>
                    <td>{vacancy.coveringCount}</td>
                    <td>
                      <span className="badge">
                        {vacancy.vacant ? 'Yes' : 'No'}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </>
  );
}
