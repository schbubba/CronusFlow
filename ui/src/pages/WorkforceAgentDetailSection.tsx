import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
} from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import { bindingRoles } from './workforceAgentsModel';
import type { WorkforceAgentsController } from './workforceAgentsController';
import { WorkforceAgentCapabilitiesSection } from './WorkforceAgentCapabilitiesSection';

export function WorkforceAgentDetailSection({
  controller,
}: {
  controller: WorkforceAgentsController;
}) {
  const {
    selectedAgent,
    setSelectedAgentId,
    detailsError,
    detailsLoading,
    canManage,
    busy,
    lifecycleReason,
    setLifecycleReason,
    transitionAgent,
    agents,
    replacementSuccessorId,
    setReplacementSuccessorId,
    setConfirmation,
    selectedBindings,
    unbindServiceIdentity,
    serviceIdentities,
    bindingServiceIdentityId,
    setBindingServiceIdentityId,
    bindingRole,
    setBindingRole,
    activeIdentityId,
    bindServiceIdentity,
  } = controller;

  if (!selectedAgent) {
    return null;
  }

  return (
                  <section
                    className="card"
                    aria-labelledby="agent-detail-heading"
                  >
                    <div className="organization-row">
                      <div>
                        <h2 id="agent-detail-heading">
                          Agent: {selectedAgent.displayName}
                        </h2>
                        <p className="muted">
                          Definition, workforce lifecycle, capabilities and
                          service identity binding.
                        </p>
                      </div>
                      <button
                        type="button"
                        onClick={() => setSelectedAgentId(null)}
                      >
                        Close agent
                      </button>
                    </div>

                    {detailsError && <ErrorNotice error={detailsError} />}
                    {detailsLoading && (
                      <LoadingState label="Loading agent details…" />
                    )}

                    <section aria-labelledby="agent-workforce-status-heading">
                      <h3 id="agent-workforce-status-heading">
                        Workforce status
                      </h3>
                      <dl className="detail-list">
                        <div>
                          <dt>Lifecycle</dt>
                          <dd>
                            <span className="badge">
                              {humanLabel(selectedAgent.lifecycle)}
                            </span>
                          </dd>
                        </div>
                        <div>
                          <dt>Operational status</dt>
                          <dd>
                            {humanLabel(selectedAgent.operationalStatus)}
                          </dd>
                        </div>
                        <div>
                          <dt>Effective from</dt>
                          <dd>{selectedAgent.effectiveFrom ?? '—'}</dd>
                        </div>
                        <div>
                          <dt>Retired at</dt>
                          <dd>{selectedAgent.retiredAt ?? '—'}</dd>
                        </div>
                        <div>
                          <dt>Superseded by</dt>
                          <dd>{selectedAgent.supersededByAgentId ?? '—'}</dd>
                        </div>
                        <div>
                          <dt>Suspended reason</dt>
                          <dd>{selectedAgent.suspendedReason ?? '—'}</dd>
                        </div>
                      </dl>

                      {canManage && selectedAgent.lifecycle !== 'retired' && (
                        <>
                          <label className="field">
                            <span>Lifecycle action reason</span>
                            <input
                              value={lifecycleReason}
                              onChange={(event) =>
                                setLifecycleReason(event.target.value)
                              }
                            />
                          </label>
                          <div className="actions">
                            {selectedAgent.lifecycle === 'provisioned' && (
                              <BusyButton
                                busy={busy}
                                onClick={() =>
                                  void transitionAgent(
                                    selectedAgent,
                                    'activate',
                                  )
                                }
                              >
                                Activate agent
                              </BusyButton>
                            )}
                            {selectedAgent.lifecycle === 'active' && (
                              <BusyButton
                                busy={busy}
                                onClick={() =>
                                  void transitionAgent(
                                    selectedAgent,
                                    'suspend',
                                  )
                                }
                              >
                                Suspend agent
                              </BusyButton>
                            )}
                            {selectedAgent.lifecycle === 'suspended' && (
                              <BusyButton
                                busy={busy}
                                onClick={() =>
                                  void transitionAgent(
                                    selectedAgent,
                                    'resume',
                                  )
                                }
                              >
                                Resume agent
                              </BusyButton>
                            )}
                            <BusyButton
                              busy={busy}
                              onClick={() =>
                                setConfirmation({
                                  kind: 'retire',
                                  agent: selectedAgent,
                                })
                              }
                            >
                              Retire agent
                            </BusyButton>
                          </div>
                          {agents.some(
                            (agent) =>
                              agent.agentId !== selectedAgent.agentId &&
                              agent.lifecycle !== 'retired',
                          ) && (
                            <form
                              className="form-grid"
                              aria-label="Replace agent"
                              onSubmit={(event) => {
                                event.preventDefault();
                                const successor = agents.find(
                                  (agent) =>
                                    agent.agentId === replacementSuccessorId,
                                );
                                if (!successor) {
                                  return;
                                }
                                setConfirmation({
                                  kind: 'replace',
                                  agent: selectedAgent,
                                  successorId: successor.agentId,
                                  successorName: successor.displayName,
                                });
                              }}
                            >
                              <label className="field">
                                <span>Successor agent</span>
                                <select
                                  required
                                  value={replacementSuccessorId}
                                  onChange={(event) =>
                                    setReplacementSuccessorId(
                                      event.target.value,
                                    )
                                  }
                                >
                                  <option value="">
                                    Select a successor
                                  </option>
                                  {agents
                                    .filter(
                                      (agent) =>
                                        agent.agentId !==
                                          selectedAgent.agentId &&
                                        agent.lifecycle !== 'retired',
                                    )
                                    .map((agent) => (
                                      <option
                                        key={agent.agentId}
                                        value={agent.agentId}
                                      >
                                        {agent.displayName}
                                      </option>
                                    ))}
                                </select>
                              </label>
                              <div className="actions">
                                <BusyButton busy={busy} type="submit">
                                  Replace agent
                                </BusyButton>
                              </div>
                            </form>
                          )}
                        </>
                      )}
                    </section>

                    <section aria-labelledby="agent-service-identity-heading">
                      <h3 id="agent-service-identity-heading">
                        Service identity
                      </h3>
                      <p className="muted">
                        Service identity binding attaches a technical credential
                        to this agent. It is separate from workforce status and
                        does not change the agent lifecycle.
                      </p>
                      {detailsLoading || detailsError ? null : selectedBindings.length === 0 ? (
                        <EmptyState>
                          No service identity is bound to this agent.
                        </EmptyState>
                      ) : (
                        <div className="table-wrap">
                          <table className="table">
                            <thead>
                              <tr>
                                <th scope="col">Service identity</th>
                                <th scope="col">Binding role</th>
                                <th scope="col">Bound at</th>
                                <th scope="col">Status</th>
                                <th scope="col">Actions</th>
                              </tr>
                            </thead>
                            <tbody>
                              {selectedBindings.map((binding) => (
                                <tr key={binding.bindingId}>
                                  <th scope="row">
                                    <code>{binding.serviceIdentityId}</code>
                                  </th>
                                  <td>{humanLabel(binding.bindingRole)}</td>
                                  <td>{binding.boundAt}</td>
                                  <td>
                                    <span className="badge">
                                      {binding.unboundAt ? 'Unbound' : 'Active'}
                                    </span>
                                  </td>
                                  <td>
                                    {canManage && !binding.unboundAt && (
                                      <button
                                        type="button"
                                        disabled={busy}
                                        aria-label={`Unbind ${binding.serviceIdentityId}`}
                                        onClick={() =>
                                          void unbindServiceIdentity(binding)
                                        }
                                      >
                                        Unbind
                                      </button>
                                    )}
                                  </td>
                                </tr>
                              ))}
                            </tbody>
                          </table>
                        </div>
                      )}

                      {canManage && selectedAgent.lifecycle !== 'retired' && (
                        <form
                          className="form-grid"
                          aria-label="Bind service identity"
                          onSubmit={(event) =>
                            void bindServiceIdentity(event)
                          }
                        >
                          {serviceIdentities.length > 0 ? (
                            <label className="field">
                              <span>Service identity</span>
                              <select
                                required
                                value={bindingServiceIdentityId}
                                onChange={(event) =>
                                  setBindingServiceIdentityId(
                                    event.target.value,
                                  )
                                }
                              >
                                <option value="">Select a service identity</option>
                                {serviceIdentities
                                  .filter(
                                    (identity) =>
                                      identity.status === 'active' ||
                                      identity.serviceIdentityId ===
                                        activeIdentityId,
                                  )
                                  .map((identity) => (
                                    <option
                                      key={identity.serviceIdentityId}
                                      value={identity.serviceIdentityId}
                                    >
                                      {identity.name} ({identity.status})
                                    </option>
                                  ))}
                              </select>
                            </label>
                          ) : (
                            <label className="field">
                              <span>Service identity</span>
                              <input
                                required
                                value={bindingServiceIdentityId}
                                onChange={(event) =>
                                  setBindingServiceIdentityId(
                                    event.target.value,
                                  )
                                }
                                placeholder="service identity id"
                              />
                            </label>
                          )}
                          <label className="field">
                            <span>Binding role</span>
                            <select
                              value={bindingRole}
                              onChange={(event) =>
                                setBindingRole(event.target.value)
                              }
                            >
                              {bindingRoles.map((role) => (
                                <option key={role} value={role}>
                                  {humanLabel(role)}
                                </option>
                              ))}
                            </select>
                          </label>
                          <div className="actions">
                            <BusyButton busy={busy} type="submit">
                              Bind service identity
                            </BusyButton>
                          </div>
                        </form>
                      )}
                    </section>
      <WorkforceAgentCapabilitiesSection controller={controller} />
    </section>
  );
}
