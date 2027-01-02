import { BusyButton, EmptyState } from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import {
  responsibilityCategories,
  responsibilityTargetKinds,
} from './organizationGovernanceModel';
import type { OrganizationGovernanceState } from './useOrganizationGovernance';

type Props = { g: OrganizationGovernanceState };

export function OrganizationGovernanceResponsibilitiesSection({ g }: Props) {
  const { responsibilities, canManage, busy, createResponsibility, responsibilityCode, setResponsibilityCode, responsibilityTitle, setResponsibilityTitle, responsibilityCategory, setResponsibilityCategory, responsibilityDescription, setResponsibilityDescription, setArchiveTarget, responsibilityAssignments, responsibilityLabel, responsibilityTargetLabel, endResponsibilityAssignment, createResponsibilityAssignment, respAssignmentResponsibilityId, setRespAssignmentResponsibilityId, respAssignmentTargetKind, setRespAssignmentTargetKind, respAssignmentTargetId, setRespAssignmentTargetId, respAssignmentEffectiveFrom, setRespAssignmentEffectiveFrom, targetOptions } = g;
  return (
              <section
                className="card"
                aria-labelledby="responsibilities-heading"
              >
                <h2 id="responsibilities-heading">Responsibilities</h2>
                <p className="muted">
                  Responsibility definitions describe expected outcomes and can
                  be assigned to roles, units, positions, members and agents.
                </p>
                {canManage && (
                  <form
                    className="form-grid"
                    aria-label="Create responsibility"
                    onSubmit={(event) => void createResponsibility(event)}
                  >
                    <label className="field">
                      <span>Responsibility code</span>
                      <input
                        required
                        value={responsibilityCode}
                        onChange={(event) =>
                          setResponsibilityCode(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Responsibility title</span>
                      <input
                        required
                        value={responsibilityTitle}
                        onChange={(event) =>
                          setResponsibilityTitle(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Responsibility category</span>
                      <select
                        value={responsibilityCategory}
                        onChange={(event) =>
                          setResponsibilityCategory(event.target.value)
                        }
                      >
                        {responsibilityCategories.map((category) => (
                          <option key={category} value={category}>
                            {humanLabel(category)}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className="field">
                      <span>Responsibility description</span>
                      <input
                        value={responsibilityDescription}
                        onChange={(event) =>
                          setResponsibilityDescription(event.target.value)
                        }
                      />
                    </label>
                    <div className="actions">
                      <BusyButton busy={busy} type="submit">
                        Create responsibility
                      </BusyButton>
                    </div>
                  </form>
                )}

                {responsibilities.length === 0 ? (
                  <EmptyState>No responsibilities are recorded.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Code</th>
                          <th scope="col">Title</th>
                          <th scope="col">Category</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {responsibilities.map((responsibility) => (
                          <tr key={responsibility.responsibilityId}>
                            <th scope="row">
                              <code>{responsibility.code}</code>
                            </th>
                            <td>{responsibility.title}</td>
                            <td>{humanLabel(responsibility.category)}</td>
                            <td>
                              <span className="badge">
                                {humanLabel(responsibility.status)}
                              </span>
                            </td>
                            <td>
                              {canManage &&
                                responsibility.status !== 'archived' && (
                                  <button
                                    type="button"
                                    disabled={busy}
                                    aria-label={`Archive responsibility ${responsibility.title}`}
                                    onClick={() =>
                                      setArchiveTarget({
                                        kind: 'responsibility',
                                        responsibility,
                                      })
                                    }
                                  >
                                    Archive
                                  </button>
                                )}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}

                <section aria-labelledby="responsibility-assignments-heading">
                  <h3 id="responsibility-assignments-heading">
                    Responsibility assignments
                  </h3>
                  {responsibilityAssignments.length === 0 ? (
                    <EmptyState>
                      No responsibility assignments are recorded.
                    </EmptyState>
                  ) : (
                    <div className="table-wrap">
                      <table className="table">
                        <thead>
                          <tr>
                            <th scope="col">Responsibility</th>
                            <th scope="col">Target</th>
                            <th scope="col">Effective</th>
                            <th scope="col">Status</th>
                            <th scope="col">Actions</th>
                          </tr>
                        </thead>
                        <tbody>
                          {responsibilityAssignments.map((assignment) => (
                            <tr key={assignment.assignmentId}>
                              <th scope="row">
                                {responsibilityLabel(
                                  assignment.responsibilityId,
                                )}
                              </th>
                              <td>
                                {humanLabel(assignment.targetKind)}:{' '}
                                {responsibilityTargetLabel(assignment)}
                              </td>
                              <td>
                                {assignment.effectiveFrom} to{' '}
                                {assignment.effectiveTo ?? 'open-ended'}
                              </td>
                              <td>
                                <span className="badge">
                                  {humanLabel(assignment.status)}
                                </span>
                              </td>
                              <td>
                                {canManage &&
                                  assignment.status === 'active' && (
                                    <button
                                      type="button"
                                      disabled={busy}
                                      aria-label={`End responsibility assignment for ${responsibilityLabel(assignment.responsibilityId)}`}
                                      onClick={() =>
                                        void endResponsibilityAssignment(
                                          assignment,
                                        )
                                      }
                                    >
                                      End
                                    </button>
                                  )}
                              </td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  )}

                  {canManage && responsibilities.length > 0 && (
                    <form
                      className="form-grid"
                      aria-label="Create responsibility assignment"
                      onSubmit={(event) =>
                        void createResponsibilityAssignment(event)
                      }
                    >
                      <label className="field">
                        <span>Assignment responsibility</span>
                        <select
                          required
                          value={respAssignmentResponsibilityId}
                          onChange={(event) =>
                            setRespAssignmentResponsibilityId(
                              event.target.value,
                            )
                          }
                        >
                          <option value="">Select a responsibility</option>
                          {responsibilities
                            .filter((item) => item.status !== 'archived')
                            .map((responsibility) => (
                              <option
                                key={responsibility.responsibilityId}
                                value={responsibility.responsibilityId}
                              >
                                {responsibility.code} — {responsibility.title}
                              </option>
                            ))}
                        </select>
                      </label>
                      <label className="field">
                        <span>Responsibility assignment target kind</span>
                        <select
                          value={respAssignmentTargetKind}
                          onChange={(event) => {
                            setRespAssignmentTargetKind(event.target.value);
                            setRespAssignmentTargetId('');
                          }}
                        >
                          {responsibilityTargetKinds.map((kind) => (
                            <option key={kind} value={kind}>
                              {humanLabel(kind)}
                            </option>
                          ))}
                        </select>
                      </label>
                      {targetOptions.length > 0 ? (
                        <label className="field">
                          <span>Responsibility assignment target</span>
                          <select
                            required
                            value={respAssignmentTargetId}
                            onChange={(event) =>
                              setRespAssignmentTargetId(event.target.value)
                            }
                          >
                            <option value="">Select a target</option>
                            {targetOptions.map((option) => (
                              <option key={option.id} value={option.id}>
                                {option.label}
                              </option>
                            ))}
                          </select>
                        </label>
                      ) : (
                        <label className="field">
                          <span>Responsibility assignment target ID</span>
                          <input
                            required
                            value={respAssignmentTargetId}
                            onChange={(event) =>
                              setRespAssignmentTargetId(event.target.value)
                            }
                          />
                        </label>
                      )}
                      <label className="field">
                        <span>Responsibility assignment effective from</span>
                        <input
                          required
                          type="date"
                          value={respAssignmentEffectiveFrom}
                          onChange={(event) =>
                            setRespAssignmentEffectiveFrom(event.target.value)
                          }
                        />
                      </label>
                      <div className="actions">
                        <BusyButton busy={busy} type="submit">
                          Add responsibility assignment
                        </BusyButton>
                      </div>
                    </form>
                  )}
                </section>
              </section>
  );
}
