import { BusyButton, EmptyState, ErrorNotice } from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import type { WorkforceAgentsController } from './workforceAgentsController';

export function WorkforceAgentsListSection({
  controller,
}: {
  controller: WorkforceAgentsController;
}) {
  const {
    canManage,
    publishedDefinitions,
    provisionDefinitionId,
    setProvisionDefinitionId,
    provisionDisplayName,
    setProvisionDisplayName,
    provisionEffectiveFrom,
    setProvisionEffectiveFrom,
    busy,
    provisionAgent,
    bindingsError,
    loadAll,
    serviceIdentitiesError,
    setServiceIdentitiesReloadKey,
    agents,
    bindingsByAgent,
    bindingErrorsByAgent,
    selectedAgentId,
    setSelectedAgentId,
  } = controller;

  return (
                <section
                  className="card"
                  aria-labelledby="workforce-agents-heading"
                >
                  <h2 id="workforce-agents-heading">Agents</h2>
                  <p className="muted">
                    Workforce status describes the agent relationship. Service
                    identity is shown in a separate column because a technical
                    binding is independent from the agent lifecycle.
                  </p>
                  {bindingsError && (
                    <ErrorNotice
                      error={bindingsError}
                      title="Could not load service identity bindings"
                      onRetry={() => void loadAll()}
                      retryLabel="Reload AI workforce"
                    />
                  )}
                  {serviceIdentitiesError && (
                    <ErrorNotice
                      error={serviceIdentitiesError}
                      title="Could not load service identities"
                      onRetry={() =>
                        setServiceIdentitiesReloadKey((key) => key + 1)
                      }
                      retryLabel="Reload service identities"
                    />
                  )}

                  {canManage &&
                    (publishedDefinitions.length === 0 ? (
                      <p className="muted">
                        Publish an agent definition before provisioning an
                        agent.
                      </p>
                    ) : (
                      <form
                        className="form-grid"
                        aria-label="Provision agent"
                        onSubmit={(event) => void provisionAgent(event)}
                      >
                        <label className="field">
                          <span>Agent definition</span>
                          <select
                            required
                            value={provisionDefinitionId}
                            onChange={(event) =>
                              setProvisionDefinitionId(event.target.value)
                            }
                          >
                            <option value="">Select a definition</option>
                            {publishedDefinitions.map((definition) => (
                              <option
                                key={definition.definitionId}
                                value={definition.definitionId}
                              >
                                {definition.name} ({definition.definitionVersion})
                              </option>
                            ))}
                          </select>
                        </label>
                        <label className="field">
                          <span>Agent display name</span>
                          <input
                            required
                            value={provisionDisplayName}
                            onChange={(event) =>
                              setProvisionDisplayName(event.target.value)
                            }
                          />
                        </label>
                        <label className="field">
                          <span>Agent effective from</span>
                          <input
                            type="date"
                            value={provisionEffectiveFrom}
                            onChange={(event) =>
                              setProvisionEffectiveFrom(event.target.value)
                            }
                          />
                        </label>
                        <div className="actions">
                          <BusyButton busy={busy} type="submit">
                            Provision agent
                          </BusyButton>
                        </div>
                      </form>
                    ))}

                  {agents.length === 0 ? (
                    <EmptyState>
                      {canManage
                        ? 'No workforce agents yet.'
                        : 'No workforce agents are recorded.'}
                    </EmptyState>
                  ) : (
                    <div className="table-wrap">
                      <table className="table">
                        <thead>
                          <tr>
                            <th scope="col">Agent</th>
                            <th scope="col">Workforce status</th>
                            <th scope="col">Operational status</th>
                            <th scope="col">Service identity</th>
                            <th scope="col">Actions</th>
                          </tr>
                        </thead>
                        <tbody>
                          {agents.map((agent) => {
                            const loadedBindings =
                              bindingsByAgent[agent.agentId];
                            const activeBindings = (
                              loadedBindings ?? []
                            ).filter((binding) => !binding.unboundAt);
                            return (
                              <tr key={agent.agentId}>
                                <th scope="row">{agent.displayName}</th>
                                <td>
                                  <span className="badge">
                                    {humanLabel(agent.lifecycle)}
                                  </span>
                                </td>
                                <td>
                                  {humanLabel(agent.operationalStatus)}
                                </td>
                                <td>
                                  {bindingErrorsByAgent[agent.agentId]
                                    ? 'Bindings unavailable'
                                    : activeBindings.length === 0 ? (
                                    'Not bound'
                                  ) : (
                                    <span>
                                      {activeBindings
                                        .map(
                                          (binding) =>
                                            binding.serviceIdentityId,
                                        )
                                        .join(', ')}
                                    </span>
                                  )}
                                </td>
                                <td>
                                  <button
                                    type="button"
                                    aria-label={`Details for agent ${agent.displayName}`}
                                    aria-pressed={
                                      agent.agentId === selectedAgentId
                                    }
                                    onClick={() =>
                                      setSelectedAgentId(agent.agentId)
                                    }
                                  >
                                    Details
                                  </button>
                                </td>
                              </tr>
                            );
                          })}
                        </tbody>
                      </table>
                    </div>
                  )}
                </section>
  );
}
