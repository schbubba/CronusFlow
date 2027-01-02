import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
} from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import type { OrganizationGovernanceState } from './useOrganizationGovernance';

type Props = { g: OrganizationGovernanceState };

export function OrganizationGovernanceRoleDetail({ g }: Props) {
  const { selectedRole: currentSelectedRole, setSelectedRoleId, mappingsError, mappingsLoading, roleAuthorities, authorityLabel, canManage, busy, detachAuthority, availableAuthorities, attachAuthorityId, setAttachAuthorityId, attachAuthority, roleResponsibilities, responsibilityLabel, detachResponsibility, availableResponsibilities, attachResponsibilityId, setAttachResponsibilityId, attachResponsibility, selectedRoleAssignments, holderLabel, unitLabel, endRoleAssignment, createRoleAssignment, assignmentHolderKind, setAssignmentHolderKind, assignmentHolderId, setAssignmentHolderId, roleHolderOptions, assignmentScopeKind, setAssignmentScopeKind, assignmentUnitId, setAssignmentUnitId, assignmentEffectiveFrom, setAssignmentEffectiveFrom, assignmentNotes, setAssignmentNotes, units } = g;
  const selectedRole = currentSelectedRole!;
  return (
                <section className="card" aria-labelledby="role-detail-heading">
                  <div className="organization-row">
                    <div>
                      <h2 id="role-detail-heading">
                        Role: {selectedRole.name}
                      </h2>
                      <p className="muted">
                        {selectedRole.description ||
                          'Accountability role details.'}{' '}
                        This role does not grant CronusFlow permissions.
                      </p>
                    </div>
                    <button
                      type="button"
                      onClick={() => setSelectedRoleId(null)}
                    >
                      Close role
                    </button>
                  </div>

                  {mappingsError && <ErrorNotice error={mappingsError} />}
                  {mappingsLoading && (
                    <LoadingState label="Loading role mappings…" />
                  )}

                  <section aria-labelledby="role-authorities-heading">
                    <h3 id="role-authorities-heading">
                      Approval authorities
                    </h3>
                    {roleAuthorities.length === 0 ? (
                      <EmptyState>
                        No approval authorities are attached to this role.
                      </EmptyState>
                    ) : (
                      <ul
                        className="list"
                        aria-label="Role approval authorities"
                      >
                        {roleAuthorities.map((binding) => (
                          <li key={binding.authorityId} className="list-item">
                            <strong>
                              {authorityLabel(binding.authorityId)}
                            </strong>
                            {binding.constraintJson && (
                              <p className="muted small">
                                Constraints: {binding.constraintJson}
                              </p>
                            )}
                            {canManage && (
                              <>
                                {' '}
                                <button
                                  type="button"
                                  disabled={busy}
                                  aria-label={`Detach authority ${authorityLabel(binding.authorityId)}`}
                                  onClick={() =>
                                    void detachAuthority(binding)
                                  }
                                >
                                  Detach
                                </button>
                              </>
                            )}
                          </li>
                        ))}
                      </ul>
                    )}
                    {canManage && (
                      <form
                        className="form-grid"
                        aria-label="Attach authority to role"
                        onSubmit={(event) => void attachAuthority(event)}
                      >
                        <label className="field">
                          <span>Authority to attach</span>
                          <select
                            required
                            value={attachAuthorityId}
                            onChange={(event) =>
                              setAttachAuthorityId(event.target.value)
                            }
                          >
                            <option value="">Select an authority</option>
                            {availableAuthorities.map((authority) => (
                              <option
                                key={authority.authorityId}
                                value={authority.authorityId}
                              >
                                {authority.authorityCode} — {authority.title}
                              </option>
                            ))}
                          </select>
                        </label>
                        <div className="actions">
                          <BusyButton
                            busy={busy}
                            type="submit"
                            disabled={!attachAuthorityId}
                          >
                            Attach authority
                          </BusyButton>
                        </div>
                      </form>
                    )}
                    {!canManage && (
                      <p className="muted">
                        Attaching approval authorities needs governance.manage.
                      </p>
                    )}
                  </section>

                  <section aria-labelledby="role-responsibilities-heading">
                    <h3 id="role-responsibilities-heading">Responsibilities</h3>
                    {roleResponsibilities.length === 0 ? (
                      <EmptyState>
                        No responsibilities are attached to this role.
                      </EmptyState>
                    ) : (
                      <ul
                        className="list"
                        aria-label="Role responsibilities"
                      >
                        {roleResponsibilities.map((binding) => (
                          <li
                            key={binding.responsibilityId}
                            className="list-item"
                          >
                            <strong>
                              {responsibilityLabel(binding.responsibilityId)}
                            </strong>
                            {canManage && (
                              <>
                                {' '}
                                <button
                                  type="button"
                                  disabled={busy}
                                  aria-label={`Detach responsibility ${responsibilityLabel(binding.responsibilityId)}`}
                                  onClick={() =>
                                    void detachResponsibility(binding)
                                  }
                                >
                                  Detach
                                </button>
                              </>
                            )}
                          </li>
                        ))}
                      </ul>
                    )}
                    {canManage && (
                      <form
                        className="form-grid"
                        aria-label="Attach responsibility to role"
                        onSubmit={(event) =>
                          void attachResponsibility(event)
                        }
                      >
                        <label className="field">
                          <span>Responsibility to attach</span>
                          <select
                            required
                            value={attachResponsibilityId}
                            onChange={(event) =>
                              setAttachResponsibilityId(event.target.value)
                            }
                          >
                            <option value="">Select a responsibility</option>
                            {availableResponsibilities.map((responsibility) => (
                              <option
                                key={responsibility.responsibilityId}
                                value={responsibility.responsibilityId}
                              >
                                {responsibility.code} — {responsibility.title}
                              </option>
                            ))}
                          </select>
                        </label>
                        <div className="actions">
                          <BusyButton
                            busy={busy}
                            type="submit"
                            disabled={!attachResponsibilityId}
                          >
                            Attach responsibility
                          </BusyButton>
                        </div>
                      </form>
                    )}
                  </section>

                  <section aria-labelledby="role-assignments-heading">
                    <h3 id="role-assignments-heading">
                      Assignments for this role
                    </h3>
                    {selectedRoleAssignments.length === 0 ? (
                      <EmptyState>
                        No assignments for this organizational role.
                      </EmptyState>
                    ) : (
                      <div className="table-wrap">
                        <table className="table">
                          <thead>
                            <tr>
                              <th scope="col">Holder</th>
                              <th scope="col">Scope</th>
                              <th scope="col">Effective</th>
                              <th scope="col">Status</th>
                              <th scope="col">Actions</th>
                            </tr>
                          </thead>
                          <tbody>
                            {selectedRoleAssignments.map((assignment) => (
                              <tr key={assignment.assignmentId}>
                                <th scope="row">
                                  {holderLabel(
                                    assignment.holderKind,
                                    assignment.humanMemberId,
                                    assignment.agentId,
                                  )}
                                </th>
                                <td>
                                  {humanLabel(assignment.scopeKind)}
                                  {assignment.scopeUnitId
                                    ? ` · ${unitLabel(assignment.scopeUnitId)}`
                                    : ''}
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
                                        aria-label={`End role assignment for ${holderLabel(assignment.holderKind, assignment.humanMemberId, assignment.agentId)}`}
                                        onClick={() =>
                                          void endRoleAssignment(assignment)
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

                    {canManage && selectedRole.status !== 'archived' && (
                      <form
                        className="form-grid"
                        aria-label="Create role assignment"
                        onSubmit={(event) => void createRoleAssignment(event)}
                      >
                        <label className="field">
                          <span>Role assignment holder kind</span>
                          <select
                            value={assignmentHolderKind}
                            onChange={(event) => {
                              setAssignmentHolderKind(event.target.value);
                              setAssignmentHolderId('');
                            }}
                          >
                            <option value="human">Human</option>
                            <option value="agent">Agent</option>
                          </select>
                        </label>
                        {roleHolderOptions.length > 0 ? (
                          <label className="field">
                            <span>
                              {assignmentHolderKind === 'human'
                                ? 'Role assignment member'
                                : 'Role assignment agent'}
                            </span>
                            <select
                              required
                              value={assignmentHolderId}
                              onChange={(event) =>
                                setAssignmentHolderId(event.target.value)
                              }
                            >
                              <option value="">Select a holder</option>
                              {roleHolderOptions.map((option) => (
                                <option key={option.id} value={option.id}>
                                  {option.label}
                                </option>
                              ))}
                            </select>
                          </label>
                        ) : (
                          <label className="field">
                            <span>
                              {assignmentHolderKind === 'human'
                                ? 'Role assignment member ID'
                                : 'Role assignment agent ID'}
                            </span>
                            <input
                              required
                              value={assignmentHolderId}
                              onChange={(event) =>
                                setAssignmentHolderId(event.target.value)
                              }
                            />
                          </label>
                        )}
                        <label className="field">
                          <span>Role assignment scope</span>
                          <select
                            value={assignmentScopeKind}
                            onChange={(event) =>
                              setAssignmentScopeKind(event.target.value)
                            }
                          >
                            <option value="organization">Organization</option>
                            <option value="unit">Unit</option>
                          </select>
                        </label>
                        {assignmentScopeKind === 'unit' && (
                          units.length > 0 ? (
                            <label className="field">
                              <span>Role assignment unit</span>
                              <select
                                required
                                value={assignmentUnitId}
                                onChange={(event) =>
                                  setAssignmentUnitId(event.target.value)
                                }
                              >
                                <option value="">Select a unit</option>
                                {units.map((unit) => (
                                  <option key={unit.unitId} value={unit.unitId}>
                                    {unit.name}
                                  </option>
                                ))}
                              </select>
                            </label>
                          ) : (
                            <label className="field">
                              <span>Role assignment unit ID</span>
                              <input
                                required
                                value={assignmentUnitId}
                                onChange={(event) =>
                                  setAssignmentUnitId(event.target.value)
                                }
                              />
                            </label>
                          )
                        )}
                        <label className="field">
                          <span>Role assignment effective from</span>
                          <input
                            required
                            type="date"
                            value={assignmentEffectiveFrom}
                            onChange={(event) =>
                              setAssignmentEffectiveFrom(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Role assignment notes</span>
                          <input
                            value={assignmentNotes}
                            onChange={(event) =>
                              setAssignmentNotes(event.target.value)
                            }
                          />
                        </label>
                        <div className="actions">
                          <BusyButton busy={busy} type="submit">
                            Add role assignment
                          </BusyButton>
                        </div>
                      </form>
                    )}
                  </section>
                </section>
  );
}
