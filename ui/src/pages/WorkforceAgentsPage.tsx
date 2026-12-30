import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type AgentCapability,
  type AgentDefinition,
  type AgentLifecycleEvent,
  type AgentServiceBinding,
  type ServiceIdentity,
  type WorkforceAgent,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { PageHeader } from '../components/PageHeader';
import {
  humanLabel,
  todayDate,
  useOrganizationForPage,
  WorkforceSectionNav,
} from './workforce/shared';

const bindingRoles = ['execution', 'reporting', 'other'] as const;

type AgentConfirmation =
  | { kind: 'retire'; agent: WorkforceAgent }
  | {
      kind: 'replace';
      agent: WorkforceAgent;
      successorId: string;
      successorName: string;
    };

export function WorkforceAgentsPage() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const {
    selected: organization,
    loading: organizationLoading,
    loadError: organizationError,
    has,
  } = useOrganizationForPage(organizationId);
  const canRead = has('workforce.read');
  const canManage = has('workforce.manage');
  const canReadServiceIdentities = has('organization.service_identities.read');
  const alive = useRef(true);
  const detailRequestId = useRef(0);
  const loadRequestId = useRef(0);

  const [definitions, setDefinitions] = useState<AgentDefinition[]>([]);
  const [agents, setAgents] = useState<WorkforceAgent[]>([]);
  const [serviceIdentities, setServiceIdentities] = useState<ServiceIdentity[]>(
    [],
  );
  const [bindingsByAgent, setBindingsByAgent] = useState<
    Record<string, AgentServiceBinding[]>
  >({});
  const [bindingErrorsByAgent, setBindingErrorsByAgent] = useState<
    Record<string, ErrorState>
  >({});
  const [serviceIdentitiesError, setServiceIdentitiesError] =
    useState<ErrorState | null>(null);
  const [serviceIdentitiesReloadKey, setServiceIdentitiesReloadKey] =
    useState(0);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [mutationError, setMutationError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [definitionKey, setDefinitionKey] = useState('');
  const [definitionName, setDefinitionName] = useState('');
  const [definitionPurpose, setDefinitionPurpose] = useState('');
  const [definitionVersion, setDefinitionVersion] = useState('1.0.0');
  const [provisionDefinitionId, setProvisionDefinitionId] = useState('');
  const [provisionDisplayName, setProvisionDisplayName] = useState('');
  const [provisionEffectiveFrom, setProvisionEffectiveFrom] = useState(todayDate());

  const [selectedAgentId, setSelectedAgentId] = useState<string | null>(null);
  const [capabilities, setCapabilities] = useState<AgentCapability[]>([]);
  const [lifecycleEvents, setLifecycleEvents] = useState<AgentLifecycleEvent[]>(
    [],
  );
  const [selectedBindings, setSelectedBindings] = useState<
    AgentServiceBinding[]
  >([]);
  const [detailsLoading, setDetailsLoading] = useState(false);
  const [detailsError, setDetailsError] = useState<ErrorState | null>(null);
  const [capabilityCode, setCapabilityCode] = useState('');
  const [bindingServiceIdentityId, setBindingServiceIdentityId] = useState('');
  const [bindingRole, setBindingRole] = useState('execution');
  const [lifecycleReason, setLifecycleReason] = useState('');
  const [replacementSuccessorId, setReplacementSuccessorId] = useState('');
  const [confirmation, setConfirmation] = useState<AgentConfirmation | null>(
    null,
  );

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    detailRequestId.current += 1;
    loadRequestId.current += 1;
    setLoading(false);
    setDefinitions([]);
    setAgents([]);
    setBindingsByAgent({});
    setBindingErrorsByAgent({});
    setServiceIdentitiesError(null);
    setSelectedAgentId(null);
    setMutationError(null);
    setNotice(null);
    setDetailsError(null);
    setDetailsLoading(false);
  }, [organizationId]);

  const loadAll = useCallback(async () => {
    if (!canRead) {
      return;
    }
    const requestId = loadRequestId.current + 1;
    loadRequestId.current = requestId;
    setLoading(true);
    setLoadError(null);
    try {
      const [definitionResult, agentResult] = await Promise.all([
        api.agentDefinitions(organizationId),
        api.workforceAgents(organizationId),
      ]);
      if (!alive.current || loadRequestId.current !== requestId) {
        return;
      }
      const bindingResults = await Promise.allSettled(
        agentResult.agents.map(async (agent) => {
          const result = await api.agentServiceBindings(
            organizationId,
            agent.agentId,
          );
          return [agent.agentId, result.serviceBindings] as const;
        }),
      );
      if (!alive.current || loadRequestId.current !== requestId) {
        return;
      }
      const bindingEntries: [string, AgentServiceBinding[]][] = [];
      const bindingErrors: Record<string, ErrorState> = {};
      for (let index = 0; index < bindingResults.length; index += 1) {
        const result = bindingResults[index];
        if (result.status === 'fulfilled') {
          bindingEntries.push([result.value[0], result.value[1]]);
        } else {
          bindingErrors[agentResult.agents[index].agentId] = errorState(
            result.reason,
          );
        }
      }
      setDefinitions(definitionResult.agentDefinitions);
      setAgents(agentResult.agents);
      setProvisionDefinitionId((current) => {
        if (
          current &&
          definitionResult.agentDefinitions.some(
            (item) => item.definitionId === current && item.status === 'published',
          )
        ) {
          return current;
        }
        return (
          definitionResult.agentDefinitions.find(
            (item) => item.status === 'published',
          )?.definitionId ?? ''
        );
      });
      setBindingsByAgent(Object.fromEntries(bindingEntries));
      setBindingErrorsByAgent(bindingErrors);
    } catch (cause) {
      if (alive.current && loadRequestId.current === requestId) {
        setLoadError(errorState(cause));
      }
    } finally {
      if (alive.current && loadRequestId.current === requestId) {
        setLoading(false);
      }
    }
  }, [canRead, organizationId]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  useEffect(() => {
    if (!canReadServiceIdentities || !canRead) {
      setServiceIdentities([]);
      setServiceIdentitiesError(null);
      return;
    }
    let active = true;
    setServiceIdentitiesError(null);
    api
      .serviceIdentities(organizationId)
      .then((list) => {
        if (active) {
          setServiceIdentities(list);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setServiceIdentities([]);
          setServiceIdentitiesError(errorState(cause));
        }
      });
    return () => {
      active = false;
    };
  }, [
    canRead,
    canReadServiceIdentities,
    organizationId,
    serviceIdentitiesReloadKey,
  ]);

  const selectedAgent =
    agents.find((agent) => agent.agentId === selectedAgentId) ?? null;

  const loadAgentDetails = useCallback(
    async (agentId: string) => {
      if (!organizationId) {
        return;
      }
      const requestId = detailRequestId.current + 1;
      detailRequestId.current = requestId;
      setDetailsLoading(true);
      setDetailsError(null);
      setCapabilities([]);
      setLifecycleEvents([]);
      setSelectedBindings([]);
      try {
        const [capabilityResult, eventResult, bindingResult] =
          await Promise.all([
            api.agentCapabilities(organizationId, agentId),
            api.agentLifecycleEvents(organizationId, agentId),
            api.agentServiceBindings(organizationId, agentId),
          ]);
        if (alive.current && detailRequestId.current === requestId) {
          setCapabilities(capabilityResult.capabilities);
          setLifecycleEvents(eventResult.lifecycleEvents);
          setSelectedBindings(bindingResult.serviceBindings);
          setBindingsByAgent((current) => ({
            ...current,
            [agentId]: bindingResult.serviceBindings,
          }));
          setBindingErrorsByAgent((current) => {
            if (!(agentId in current)) {
              return current;
            }
            const next = { ...current };
            delete next[agentId];
            return next;
          });
        }
      } catch (cause) {
        if (alive.current && detailRequestId.current === requestId) {
          setDetailsError(errorState(cause));
        }
      } finally {
        if (alive.current && detailRequestId.current === requestId) {
          setDetailsLoading(false);
        }
      }
    },
    [organizationId],
  );

  useEffect(() => {
    if (selectedAgentId) {
      setCapabilityCode('');
      setLifecycleReason('');
      setReplacementSuccessorId('');
      setConfirmation(null);
      setBindingServiceIdentityId(
        serviceIdentities.find((identity) => identity.status === 'active')
          ?.serviceIdentityId ?? '',
      );
      void loadAgentDetails(selectedAgentId);
    } else {
      detailRequestId.current += 1;
      setDetailsLoading(false);
      setDetailsError(null);
      setCapabilities([]);
      setLifecycleEvents([]);
      setSelectedBindings([]);
    }
  }, [loadAgentDetails, selectedAgentId, serviceIdentities]);

  const replaceAgent = (updated: WorkforceAgent) => {
    setAgents((current) =>
      current.map((item) =>
        item.agentId === updated.agentId ? updated : item,
      ),
    );
  };

  const runAction = async (
    action: () => Promise<void>,
    successNotice: string,
  ) => {
    setBusy(true);
    setMutationError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        setNotice(successNotice);
      }
    } catch (cause) {
      if (alive.current) {
        setMutationError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  const createDefinition = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      await api.createAgentDefinition(organizationId, {
        key: definitionKey.trim(),
        name: definitionName.trim(),
        purpose: definitionPurpose.trim(),
        definitionVersion: definitionVersion.trim(),
      });
      setDefinitionKey('');
      setDefinitionName('');
      setDefinitionPurpose('');
      await loadAll();
    }, 'Agent definition created.');
  };

  const transitionDefinition = async (
    definition: AgentDefinition,
    action: 'publish' | 'deprecate',
  ) => {
    await runAction(async () => {
      const updated = await api.transitionAgentDefinition(
        organizationId,
        definition.definitionId,
        action,
        { expectedRowVersion: definition.rowVersion },
      );
      setDefinitions((current) =>
        current.map((item) =>
          item.definitionId === updated.definitionId ? updated : item,
        ),
      );
    }, action === 'publish' ? 'Definition published.' : 'Definition deprecated.');
  };

  const provisionAgent = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      const created = await api.createWorkforceAgent(organizationId, {
        definitionId: provisionDefinitionId,
        displayName: provisionDisplayName.trim(),
        effectiveFrom: provisionEffectiveFrom || null,
      });
      setProvisionDisplayName('');
      await loadAll();
      if (alive.current) {
        setSelectedAgentId(created.agentId);
      }
    }, 'Agent provisioned.');
  };

  const transitionAgent = async (
    agent: WorkforceAgent,
    action: 'activate' | 'suspend' | 'resume' | 'retire',
  ) => {
    await runAction(async () => {
      const updated = await api.transitionAgent(
        organizationId,
        agent.agentId,
        action,
        {
          expectedRowVersion: agent.rowVersion,
          reason: lifecycleReason.trim() || null,
        },
      );
      replaceAgent(updated);
      setLifecycleReason('');
      await loadAgentDetails(updated.agentId);
    }, `Agent ${{ activate: 'activated', suspend: 'suspended', resume: 'resumed', retire: 'retired' }[action]}.`);
  };

  const replaceAgentWithSuccessor = async (
    agent: WorkforceAgent,
    successorId: string,
  ) => {
    await runAction(async () => {
      await api.replaceAgent(organizationId, agent.agentId, {
        successorAgentId: successorId,
        expectedRowVersion: agent.rowVersion,
        reason: lifecycleReason.trim() || null,
      });
      setLifecycleReason('');
      setReplacementSuccessorId('');
      await loadAll();
      await loadAgentDetails(agent.agentId);
    }, 'Agent replaced.');
  };

  const addCapability = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.addAgentCapability(organizationId, selectedAgent.agentId, {
        capabilityCode: capabilityCode.trim(),
      });
      setCapabilityCode('');
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Capability added.');
  };

  const removeCapability = async (capability: AgentCapability) => {
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.removeAgentCapability(
        organizationId,
        selectedAgent.agentId,
        capability.capabilityCode,
      );
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Capability removed.');
  };

  const bindServiceIdentity = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.bindAgentServiceIdentity(
        organizationId,
        selectedAgent.agentId,
        {
          serviceIdentityId: bindingServiceIdentityId.trim(),
          bindingRole,
        },
      );
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Service identity bound.');
  };

  const unbindServiceIdentity = async (binding: AgentServiceBinding) => {
    if (!selectedAgent) {
      return;
    }
    await runAction(async () => {
      await api.unbindAgentServiceIdentity(
        organizationId,
        selectedAgent.agentId,
        binding.bindingId,
      );
      await loadAgentDetails(selectedAgent.agentId);
    }, 'Service identity unbound.');
  };

  const publishedDefinitions = definitions.filter(
    (definition) => definition.status === 'published',
  );
  const bindingsError = Object.values(bindingErrorsByAgent)[0] ?? null;
  const activeIdentityId =
    serviceIdentities.find(
      (identity) =>
        identity.serviceIdentityId === bindingServiceIdentityId &&
        identity.status === 'active',
    )?.serviceIdentityId ?? '';

  return (
    <section className="page">
      <PageHeader
        title="AI workforce"
        description={
          organization
            ? `Agent definitions, workforce agents and service bindings for ${organization.name}.`
            : 'Agent definitions, workforce agents and service bindings.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading AI workforce…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading &&
        !organizationError &&
        organization &&
        !canRead && (
          <PermissionDenied>
            Viewing the AI workforce needs workforce.read in this organization.
          </PermissionDenied>
        )}

      {!organizationLoading &&
        !organizationError &&
        organization &&
        canRead && (
          <>
            <WorkforceSectionNav
              organizationId={organizationId}
              current="agents"
            />

            {notice && (
              <p className="notice" role="status">
                {notice}
              </p>
            )}
            {mutationError && (
              <ErrorNotice
                error={mutationError}
                title="Could not save changes"
              />
            )}
            {loadError && (
              <ErrorNotice
                error={loadError}
                onRetry={() => void loadAll()}
                retryLabel="Reload AI workforce"
              />
            )}

            {loading ? (
              <LoadingState label="Loading AI workforce…" />
            ) : (
              <>
                <section
                  className="card"
                  aria-labelledby="agent-definitions-heading"
                >
                  <h2 id="agent-definitions-heading">Agent definitions</h2>
                  <p className="muted">
                    Reusable definitions describe purpose and version. Publish a
                    definition before provisioning an agent.
                  </p>

                  {canManage && (
                    <form
                      className="form-grid"
                      aria-label="Create agent definition"
                      onSubmit={(event) => void createDefinition(event)}
                    >
                      <label className="field">
                        <span>Definition key</span>
                        <input
                          required
                          value={definitionKey}
                          onChange={(event) =>
                            setDefinitionKey(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Definition name</span>
                        <input
                          required
                          value={definitionName}
                          onChange={(event) =>
                            setDefinitionName(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Purpose</span>
                        <input
                          required
                          value={definitionPurpose}
                          onChange={(event) =>
                            setDefinitionPurpose(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Definition version</span>
                        <input
                          required
                          value={definitionVersion}
                          onChange={(event) =>
                            setDefinitionVersion(event.target.value)
                          }
                        />
                      </label>
                      <div className="actions">
                        <BusyButton busy={busy} type="submit">
                          Create definition
                        </BusyButton>
                      </div>
                    </form>
                  )}

                  {definitions.length === 0 ? (
                    <EmptyState>
                      {canManage
                        ? 'No agent definitions yet.'
                        : 'No agent definitions are recorded.'}
                    </EmptyState>
                  ) : (
                    <div className="table-wrap">
                      <table className="table">
                        <thead>
                          <tr>
                            <th scope="col">Key</th>
                            <th scope="col">Name</th>
                            <th scope="col">Version</th>
                            <th scope="col">Status</th>
                            <th scope="col">Actions</th>
                          </tr>
                        </thead>
                        <tbody>
                          {definitions.map((definition) => (
                            <tr key={definition.definitionId}>
                              <td>
                                <code>{definition.key}</code>
                              </td>
                              <th scope="row">{definition.name}</th>
                              <td>{definition.definitionVersion}</td>
                              <td>
                                <span className="badge">
                                  {humanLabel(definition.status)}
                                </span>
                              </td>
                              <td>
                                {canManage &&
                                  definition.status === 'draft' && (
                                    <button
                                      type="button"
                                      disabled={busy}
                                      aria-label={`Publish ${definition.name}`}
                                      onClick={() =>
                                        void transitionDefinition(
                                          definition,
                                          'publish',
                                        )
                                      }
                                    >
                                      Publish
                                    </button>
                                  )}
                                {canManage &&
                                  definition.status === 'published' && (
                                    <button
                                      type="button"
                                      disabled={busy}
                                      aria-label={`Deprecate ${definition.name}`}
                                      onClick={() =>
                                        void transitionDefinition(
                                          definition,
                                          'deprecate',
                                        )
                                      }
                                    >
                                      Deprecate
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

                {selectedAgent && (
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

                    <section aria-labelledby="agent-capabilities-heading">
                      <h3 id="agent-capabilities-heading">Capabilities</h3>
                      {capabilities.length === 0 ? (
                        <EmptyState>No capabilities are recorded.</EmptyState>
                      ) : (
                        <ul className="list" aria-label="Agent capabilities">
                          {capabilities.map((capability) => (
                            <li
                              key={capability.capabilityId}
                              className="list-item"
                            >
                              <code>{capability.capabilityCode}</code>
                              {canManage && (
                                <>
                                  {' '}
                                  <button
                                    type="button"
                                    disabled={busy}
                                    aria-label={`Remove capability ${capability.capabilityCode}`}
                                    onClick={() =>
                                      void removeCapability(capability)
                                    }
                                  >
                                    Remove
                                  </button>
                                </>
                              )}
                            </li>
                          ))}
                        </ul>
                      )}
                      {canManage && selectedAgent.lifecycle !== 'retired' && (
                        <form
                          className="form-grid"
                          aria-label="Add capability"
                          onSubmit={(event) => void addCapability(event)}
                        >
                          <label className="field">
                            <span>Capability code</span>
                            <input
                              required
                              value={capabilityCode}
                              onChange={(event) =>
                                setCapabilityCode(event.target.value)
                              }
                            />
                          </label>
                          <div className="actions">
                            <BusyButton busy={busy} type="submit">
                              Add capability
                            </BusyButton>
                          </div>
                        </form>
                      )}
                    </section>

                    <section aria-labelledby="agent-lifecycle-events-heading">
                      <h3 id="agent-lifecycle-events-heading">
                        Lifecycle events
                      </h3>
                      {lifecycleEvents.length === 0 ? (
                        <EmptyState>No lifecycle events are recorded.</EmptyState>
                      ) : (
                        <ul
                          className="list"
                          aria-label="Agent lifecycle events"
                        >
                          {lifecycleEvents.map((item) => (
                            <li key={item.eventId} className="list-item">
                              <strong>{humanLabel(item.eventType)}</strong>
                              <p className="muted small">
                                {item.occurredAt} · {item.actorPrincipalId}
                                {item.reason ? ` · ${item.reason}` : ''}
                              </p>
                            </li>
                          ))}
                        </ul>
                      )}
                    </section>
                  </section>
                )}
              </>
            )}

            {confirmation && (
              <ConfirmDialog
                open
                title={
                  confirmation.kind === 'retire'
                    ? `Retire ${confirmation.agent.displayName}?`
                    : `Replace ${confirmation.agent.displayName}?`
                }
                confirmLabel={
                  confirmation.kind === 'retire'
                    ? 'Retire agent'
                    : 'Replace agent'
                }
                danger
                busy={busy}
                onCancel={() => {
                  if (!busy) {
                    setConfirmation(null);
                  }
                }}
                onConfirm={() => {
                  const target = confirmation;
                  setConfirmation(null);
                  if (target.kind === 'retire') {
                    void transitionAgent(target.agent, 'retire');
                  } else {
                    void replaceAgentWithSuccessor(
                      target.agent,
                      target.successorId,
                    );
                  }
                }}
              >
                {confirmation.kind === 'retire' ? (
                  <p>
                    Retiring {confirmation.agent.displayName} closes the agent
                    workforce lifecycle. Existing bindings and assignments stay
                    as history.
                  </p>
                ) : (
                  <p>
                    Replacing {confirmation.agent.displayName} retires it and
                    records {confirmation.successorName} as the successor.
                  </p>
                )}
              </ConfirmDialog>
            )}
          </>
        )}
    </section>
  );
}

export default WorkforceAgentsPage;
