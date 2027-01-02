import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
} from '../../components/shared/Feedback';
import { humanLabel, memberName } from '../../components/workforce/shared';
import type { WorkforcePositionsModel } from './useWorkforcePositionsActions';

export function WorkforcePositionsDetailSection({
  model,
}: {
  model: WorkforcePositionsModel;
}) {
  const {
    selectedPosition,
    positionLabel,
    unitName,
    selectedVacancy,
    canManage,
    busy,
    setClosingPosition,
    setSelectedPositionId,
    detailsError,
    detailsLoading,
    assignments,
    members,
    agents,
    transitionAssignment,
    endAssignment,
    createAssignment,
    holderKind,
    setHolderKind,
    holderId,
    setHolderId,
    holderOptions,
    assignmentTypes,
    assignmentType,
    setAssignmentType,
    assignmentStartDate,
    setAssignmentStartDate,
    assignmentNotes,
    setAssignmentNotes,
    positionReporting,
    positionByCode,
    positions,
    createReportingRelationship,
    reportsToPositionId,
    setReportsToPositionId,
    relationshipTypes,
    relationshipType,
    setRelationshipType,
    relationshipEffectiveFrom,
    setRelationshipEffectiveFrom,
  } = model;

  if (!selectedPosition) {
    return null;
  }

  return (
    <section
      className="card"
      aria-labelledby="position-detail-heading"
    >
      <div className="organization-row">
        <div>
          <h2 id="position-detail-heading">
            Position: {positionLabel(selectedPosition)}
          </h2>
          <p className="muted">
            Unit {unitName(selectedPosition.unitId)} · Headcount{' '}
            {selectedPosition.headcount}
            {selectedVacancy
              ? ` · Vacant: ${selectedVacancy.vacant ? 'Yes' : 'No'} (${selectedVacancy.coveringCount}/${selectedVacancy.headcount} covered)`
              : ''}
          </p>
        </div>
        <div className="actions">
          {canManage && selectedPosition.status !== 'closed' && (
            <BusyButton
              busy={busy}
              onClick={() => setClosingPosition(selectedPosition)}
            >
              Close position
            </BusyButton>
          )}
          <button
            type="button"
            onClick={() => setSelectedPositionId(null)}
          >
            Close details
          </button>
        </div>
      </div>

      {detailsError && <ErrorNotice error={detailsError} />}
      {detailsLoading && (
        <LoadingState label="Loading position details…" />
      )}

      <section aria-labelledby="position-assignments-heading">
        <h3 id="position-assignments-heading">Assignments</h3>
        {detailsLoading || detailsError ? null : assignments.length === 0 ? (
          <EmptyState>No assignments are recorded.</EmptyState>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th scope="col">Holder</th>
                  <th scope="col">Type</th>
                  <th scope="col">Start</th>
                  <th scope="col">End</th>
                  <th scope="col">Status</th>
                  <th scope="col">Actions</th>
                </tr>
              </thead>
              <tbody>
                {assignments.map((assignment) => {
                  const human =
                    assignment.humanMemberId !== null
                      ? members.find(
                          (member) =>
                            member.memberId ===
                            assignment.humanMemberId,
                        )
                      : null;
                  const agent =
                    assignment.agentId !== null
                      ? agents.find(
                          (item) =>
                            item.agentId === assignment.agentId,
                        )
                      : null;
                  const holder = human
                    ? memberName(human)
                    : agent
                      ? agent.displayName
                      : (assignment.humanMemberId ??
                        assignment.agentId ??
                        'Unknown holder');
                  return (
                    <tr key={assignment.assignmentId}>
                      <th scope="row">
                        {holder}{' '}
                        <span className="muted small">
                          ({humanLabel(assignment.holderKind)})
                        </span>
                      </th>
                      <td>{humanLabel(assignment.assignmentType)}</td>
                      <td>{assignment.startDate}</td>
                      <td>{assignment.endDate ?? '—'}</td>
                      <td>
                        <span className="badge">
                          {humanLabel(assignment.status)}
                        </span>
                      </td>
                      <td>
                        {canManage &&
                          assignment.status === 'planned' && (
                            <>
                              <button
                                type="button"
                                disabled={busy}
                                aria-label={`Activate assignment for ${holder}`}
                                onClick={() =>
                                  void transitionAssignment(
                                    assignment,
                                    'activate',
                                  )
                                }
                              >
                                Activate
                              </button>{' '}
                              <button
                                type="button"
                                disabled={busy}
                                aria-label={`Cancel assignment for ${holder}`}
                                onClick={() =>
                                  void transitionAssignment(
                                    assignment,
                                    'cancel',
                                  )
                                }
                              >
                                Cancel
                              </button>
                            </>
                          )}
                        {canManage &&
                          (assignment.status === 'active' ||
                            assignment.status === 'planned') && (
                            <button
                              type="button"
                              disabled={busy}
                              aria-label={`End assignment for ${holder}`}
                              onClick={() =>
                                void endAssignment(assignment)
                              }
                            >
                              End
                            </button>
                          )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}

        {canManage && selectedPosition.status !== 'closed' && (
          <form
            className="form-grid"
            aria-label="Add position assignment"
            onSubmit={(event) => void createAssignment(event)}
          >
            <label className="field">
              <span>Holder kind</span>
              <select
                value={holderKind}
                onChange={(event) => {
                  setHolderKind(event.target.value);
                  setHolderId('');
                }}
              >
                <option value="human">Human</option>
                <option value="agent">Agent</option>
              </select>
            </label>
            {holderOptions.length > 0 ? (
              <label className="field">
                <span>
                  {holderKind === 'human' ? 'Member' : 'Agent'}
                </span>
                <select
                  required
                  value={holderId}
                  onChange={(event) =>
                    setHolderId(event.target.value)
                  }
                >
                  <option value="">
                    Select {holderKind === 'human' ? 'a member' : 'an agent'}
                  </option>
                  {holderOptions.map((option) => (
                    <option key={option.id} value={option.id}>
                      {option.label}
                    </option>
                  ))}
                </select>
              </label>
            ) : (
              <label className="field">
                <span>
                  {holderKind === 'human' ? 'Member ID' : 'Agent ID'}
                </span>
                <input
                  required
                  value={holderId}
                  onChange={(event) =>
                    setHolderId(event.target.value)
                  }
                />
              </label>
            )}
            <label className="field">
              <span>Assignment type</span>
              <select
                value={assignmentType}
                onChange={(event) =>
                  setAssignmentType(event.target.value)
                }
              >
                {assignmentTypes.map((type) => (
                  <option key={type} value={type}>
                    {humanLabel(type)}
                  </option>
                ))}
              </select>
            </label>
            <label className="field">
              <span>Assignment start date</span>
              <input
                required
                type="date"
                value={assignmentStartDate}
                onChange={(event) =>
                  setAssignmentStartDate(event.target.value)
                }
              />
            </label>
            <label className="field">
              <span>Assignment notes</span>
              <input
                value={assignmentNotes}
                onChange={(event) =>
                  setAssignmentNotes(event.target.value)
                }
              />
            </label>
            <div className="actions">
              <BusyButton busy={busy} type="submit">
                Add assignment
              </BusyButton>
            </div>
          </form>
        )}
      </section>

      <section aria-labelledby="position-reporting-heading">
        <h3 id="position-reporting-heading">
          Position reporting relationships
        </h3>
        {detailsLoading || detailsError ? null : positionReporting.length === 0 ? (
          <EmptyState>
            No reporting relationships for this position.
          </EmptyState>
        ) : (
          <ul
            className="list"
            aria-label="Position reporting relationships"
          >
            {positionReporting.map((relationship) => (
              <li
                key={relationship.positionReportingId}
                className="list-item"
              >
                <strong>
                  Reports to{' '}
                  {positionByCode(
                    relationship.reportsToPositionId,
                  )}
                </strong>
                <p className="muted small">
                  {humanLabel(relationship.relationshipType)} ·{' '}
                  {relationship.effectiveFrom} to{' '}
                  {relationship.effectiveTo ?? 'open-ended'}
                </p>
              </li>
            ))}
          </ul>
        )}
        {canManage &&
          selectedPosition.status !== 'closed' &&
          positions.length > 1 && (
            <form
              className="form-grid"
              aria-label="Add position reporting relationship"
              onSubmit={(event) =>
                void createReportingRelationship(event)
              }
            >
              <label className="field">
                <span>Reports to position</span>
                <select
                  required
                  value={reportsToPositionId}
                  onChange={(event) =>
                    setReportsToPositionId(event.target.value)
                  }
                >
                  <option value="">Select a position</option>
                  {positions
                    .filter(
                      (position) =>
                        position.positionId !==
                        selectedPosition.positionId,
                    )
                    .map((position) => (
                      <option
                        key={position.positionId}
                        value={position.positionId}
                      >
                        {positionLabel(position)}
                      </option>
                    ))}
                </select>
              </label>
              <label className="field">
                <span>Relationship type</span>
                <select
                  value={relationshipType}
                  onChange={(event) =>
                    setRelationshipType(event.target.value)
                  }
                >
                  {relationshipTypes.map((type) => (
                    <option key={type} value={type}>
                      {humanLabel(type)}
                    </option>
                  ))}
                </select>
              </label>
              <label className="field">
                <span>Relationship effective from</span>
                <input
                  required
                  type="date"
                  value={relationshipEffectiveFrom}
                  onChange={(event) =>
                    setRelationshipEffectiveFrom(event.target.value)
                  }
                />
              </label>
              <div className="actions">
                <BusyButton busy={busy} type="submit">
                  Add reporting relationship
                </BusyButton>
              </div>
            </form>
          )}
      </section>
    </section>
  );
}
