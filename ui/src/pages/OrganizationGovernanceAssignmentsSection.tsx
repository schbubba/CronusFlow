import { humanLabel } from '../components/workforce/shared';
import type { OrganizationGovernanceState } from './useOrganizationGovernance';

type Props = { g: OrganizationGovernanceState };

export function OrganizationGovernanceAssignmentsSection({ g }: Props) {
  const { roleAssignments, roleLabel, holderLabel, unitLabel, canManage, busy, endRoleAssignment } = g;
  return (
                <section
                  className="card"
                  aria-labelledby="all-role-assignments-heading"
                >
                  <h2 id="all-role-assignments-heading">Role assignments</h2>
                  <p className="muted">
                    Effective-dated holders of organizational roles across the
                    organization.
                  </p>
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Role</th>
                          <th scope="col">Holder</th>
                          <th scope="col">Scope</th>
                          <th scope="col">Effective</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {roleAssignments.map((assignment) => (
                          <tr key={assignment.assignmentId}>
                            <th scope="row">
                              {roleLabel(assignment.orgRoleId)}
                            </th>
                            <td>
                              {holderLabel(
                                assignment.holderKind,
                                assignment.humanMemberId,
                                assignment.agentId,
                              )}
                            </td>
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
                                    aria-label={`End role assignment for ${roleLabel(assignment.orgRoleId)}`}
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
                </section>
  );
}
