import { BusyButton, EmptyState } from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import type { OrganizationGovernanceState } from './useOrganizationGovernance';

type Props = { g: OrganizationGovernanceState };

export function OrganizationGovernanceAuthoritiesSection({ g }: Props) {
  const { canManage, createAuthority, authorityCode, setAuthorityCode, authorityTitle, setAuthorityTitle, authorityActionScope, setAuthorityActionScope, authorityDescription, setAuthorityDescription, authorityRequiresHuman, setAuthorityRequiresHuman, authorityIncludeAncestors, setAuthorityIncludeAncestors, busy, authorities, setArchiveTarget } = g;
  return (
              <section className="card" aria-labelledby="authorities-heading">
                <h2 id="authorities-heading">Approval authorities</h2>
                <p className="muted">
                  Approval authorities describe who must approve actions.
                  These definitions are not CronusFlow permissions.
                </p>
                {!canManage ? (
                  <p className="muted">
                    Approval authority definitions need governance.manage.
                    Roles, responsibilities and assignments remain visible.
                  </p>
                ) : (
                  <>
                    <form
                      className="form-grid"
                      aria-label="Create approval authority"
                      onSubmit={(event) => void createAuthority(event)}
                    >
                      <label className="field">
                        <span>Authority code</span>
                        <input
                          required
                          value={authorityCode}
                          onChange={(event) =>
                            setAuthorityCode(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority title</span>
                        <input
                          required
                          value={authorityTitle}
                          onChange={(event) =>
                            setAuthorityTitle(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority action scope</span>
                        <input
                          required
                          value={authorityActionScope}
                          onChange={(event) =>
                            setAuthorityActionScope(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority description</span>
                        <input
                          value={authorityDescription}
                          onChange={(event) =>
                            setAuthorityDescription(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Authority requires human</span>
                        <select
                          value={authorityRequiresHuman}
                          onChange={(event) =>
                            setAuthorityRequiresHuman(event.target.value)
                          }
                        >
                          <option value="true">Yes</option>
                          <option value="false">No</option>
                        </select>
                      </label>
                      <label className="field">
                        <span>Authority includes ancestor units</span>
                        <select
                          value={authorityIncludeAncestors}
                          onChange={(event) =>
                            setAuthorityIncludeAncestors(event.target.value)
                          }
                        >
                          <option value="false">No</option>
                          <option value="true">Yes</option>
                        </select>
                      </label>
                      <div className="actions">
                        <BusyButton busy={busy} type="submit">
                          Create authority
                        </BusyButton>
                      </div>
                    </form>

                    {authorities.length === 0 ? (
                      <EmptyState>
                        No approval authorities are recorded.
                      </EmptyState>
                    ) : (
                      <div className="table-wrap">
                        <table className="table">
                          <thead>
                            <tr>
                              <th scope="col">Code</th>
                              <th scope="col">Title</th>
                              <th scope="col">Action scope</th>
                              <th scope="col">Requires human</th>
                              <th scope="col">Status</th>
                              <th scope="col">Actions</th>
                            </tr>
                          </thead>
                          <tbody>
                            {authorities.map((authority) => (
                              <tr key={authority.authorityId}>
                                <th scope="row">
                                  <code>{authority.authorityCode}</code>
                                </th>
                                <td>{authority.title}</td>
                                <td>{authority.actionScope}</td>
                                <td>{authority.requiresHuman ? 'Yes' : 'No'}</td>
                                <td>
                                  <span className="badge">
                                    {humanLabel(authority.status)}
                                  </span>
                                </td>
                                <td>
                                  {authority.status !== 'archived' && (
                                    <button
                                      type="button"
                                      disabled={busy}
                                      aria-label={`Archive authority ${authority.title}`}
                                      onClick={() =>
                                        setArchiveTarget({
                                          kind: 'authority',
                                          authority,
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
                  </>
                )}
              </section>
  );
}
