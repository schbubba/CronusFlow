import { BusyButton, EmptyState } from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import type { OrganizationGovernanceState } from './useOrganizationGovernance';

type Props = { g: OrganizationGovernanceState };

export function OrganizationGovernanceRolesSection({ g }: Props) {
  const { roles, canManage, busy, createRole, roleCode, setRoleCode, roleName, setRoleName, roleDescription, setRoleDescription, roleScopeKind, setRoleScopeKind, selectedRoleId, setSelectedRoleId, setArchiveTarget } = g;
  return (
              <section
                className="card"
                aria-labelledby="organizational-roles-heading"
              >
                <h2 id="organizational-roles-heading">
                  Organizational roles
                </h2>
                <p className="muted">
                  Roles group accountability, responsibilities and approval
                  authorities. They are separate from CronusFlow permissions.
                </p>
                {canManage && (
                  <form
                    className="form-grid"
                    aria-label="Create organizational role"
                    onSubmit={(event) => void createRole(event)}
                  >
                    <label className="field">
                      <span>Role code</span>
                      <input
                        required
                        value={roleCode}
                        onChange={(event) => setRoleCode(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Role name</span>
                      <input
                        required
                        value={roleName}
                        onChange={(event) => setRoleName(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Role description</span>
                      <input
                        value={roleDescription}
                        onChange={(event) =>
                          setRoleDescription(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Role scope</span>
                      <select
                        value={roleScopeKind}
                        onChange={(event) =>
                          setRoleScopeKind(event.target.value)
                        }
                      >
                        <option value="organization">Organization</option>
                        <option value="unit">Unit</option>
                      </select>
                    </label>
                    <div className="actions">
                      <BusyButton busy={busy} type="submit">
                        Create role
                      </BusyButton>
                    </div>
                  </form>
                )}

                {roles.length === 0 ? (
                  <EmptyState>No organizational roles are recorded.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Code</th>
                          <th scope="col">Name</th>
                          <th scope="col">Scope</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {roles.map((role) => (
                          <tr key={role.orgRoleId}>
                            <th scope="row">
                              <code>{role.code}</code>
                            </th>
                            <td>{role.name}</td>
                            <td>{humanLabel(role.scopeKind)}</td>
                            <td>
                              <span className="badge">
                                {humanLabel(role.status)}
                              </span>
                            </td>
                            <td>
                              <button
                                type="button"
                                aria-label={`Details for role ${role.name}`}
                                aria-pressed={
                                  role.orgRoleId === selectedRoleId
                                }
                                onClick={() =>
                                  setSelectedRoleId(role.orgRoleId)
                                }
                              >
                                Details
                              </button>{' '}
                              {canManage && role.status !== 'archived' && (
                                <button
                                  type="button"
                                  disabled={busy}
                                  aria-label={`Archive role ${role.name}`}
                                  onClick={() =>
                                    setArchiveTarget({ kind: 'role', role })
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
              </section>
  );
}
