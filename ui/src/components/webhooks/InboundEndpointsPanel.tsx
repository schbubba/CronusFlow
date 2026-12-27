import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api } from '../../api/client';
import {
  webhooksApi,
  type WebhookInboundEndpoint,
} from '../../api/webhooksApi';
import { errorMessage, when } from '../../lib/format';
import { useAsyncLoad } from '../../lib/useAsyncLoad';
import { loadOrganizationProjects } from '../../pages/organizations/organizationProjects';
import { ConfirmDialog } from '../ConfirmDialog';
import { EmptyState, ErrorNotice, LoadingState } from '../Feedback';
import { StatusBadge } from '../StatusBadge';
import {
  buildInputMapping,
  defaultMappingRows,
  mappingRowsFromInput,
  type MappingRow,
  type MappingSource,
  type WorkflowInput,
} from './webhookMapping';
import { WebhookSecretControls } from './WebhookSecretControls';

interface InboundEndpointsPanelProps {
  organizationId: string;
  onChanged: () => void;
}

export function InboundEndpointsPanel({
  organizationId,
  onChanged,
}: InboundEndpointsPanelProps) {
  const endpoints = useAsyncLoad(() => webhooksApi.inboundEndpoints(), true);
  const options = useAsyncLoad(async () => {
    const [projects, identities, workflows] = await Promise.all([
      loadOrganizationProjects(organizationId),
      api.serviceIdentities(organizationId),
      api.listWorkflows(),
    ]);
    return {
      projects: projects.filter((project) => project.status === 'active'),
      identities: identities.filter((identity) => identity.status === 'active'),
      workflows: workflows.packages,
    };
  }, Boolean(organizationId));

  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [deleteTarget, setDeleteTarget] =
    useState<WebhookInboundEndpoint | null>(null);
  const [deleting, setDeleting] = useState(false);

  const [editingId, setEditingId] = useState<string | null>(null);
  const [editingStatus, setEditingStatus] = useState<'active' | 'disabled'>(
    'active',
  );
  const [name, setName] = useState('');
  const [projectId, setProjectId] = useState('');
  const [workflowId, setWorkflowId] = useState('');
  const [workflowVersion, setWorkflowVersion] = useState('');
  const [serviceIdentityId, setServiceIdentityId] = useState('');
  const [maxBodyBytes, setMaxBodyBytes] = useState('16384');
  const [rateLimitPerMinute, setRateLimitPerMinute] = useState('60');
  const [replayWindowSeconds, setReplayWindowSeconds] = useState('300');

  const [workflowInputs, setWorkflowInputs] = useState<WorkflowInput[] | null>(
    null,
  );
  const [workflowLoading, setWorkflowLoading] = useState(false);
  const [workflowError, setWorkflowError] = useState<string | null>(null);
  const [mappingRows, setMappingRows] = useState<Record<string, MappingRow>>(
    {},
  );
  const [mappingSeed, setMappingSeed] = useState(0);
  const pendingMapping = useRef<unknown | null>(null);

  const workflowKey =
    workflowId && workflowVersion ? `${workflowId}@${workflowVersion}` : '';

  useEffect(() => {
    const loaded = options.data;
    if (!loaded) {
      return;
    }
    setProjectId((current) => current || loaded.projects[0]?.projectId || '');
    setServiceIdentityId(
      (current) => current || loaded.identities[0]?.serviceIdentityId || '',
    );
    if (!workflowId && loaded.workflows[0]) {
      const first = loaded.workflows[0];
      setWorkflowId(first.id);
      setWorkflowVersion(first.version);
    }
  }, [options.data, workflowId]);

  useEffect(() => {
    if (!workflowId || !workflowVersion) {
      setWorkflowInputs(null);
      setMappingRows({});
      setWorkflowError(null);
      setWorkflowLoading(false);
      return undefined;
    }
    let active = true;
    setWorkflowLoading(true);
    setWorkflowError(null);
    api
      .getWorkflow(workflowId, workflowVersion)
      .then((detail) => {
        if (!active) {
          return;
        }
        const inputs: WorkflowInput[] = detail.inputs.map((input) => ({
          name: input.name,
          required: input.required,
          description: input.description,
        }));
        setWorkflowInputs(inputs);
        const existing = pendingMapping.current;
        pendingMapping.current = null;
        setMappingRows(
          existing
            ? mappingRowsFromInput(existing, inputs)
            : defaultMappingRows(inputs),
        );
      })
      .catch((cause: unknown) => {
        if (active) {
          setWorkflowError(errorMessage(cause));
          setWorkflowInputs(null);
          setMappingRows({});
        }
      })
      .finally(() => {
        if (active) {
          setWorkflowLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [workflowId, workflowVersion, mappingSeed]);

  const resetForm = () => {
    setEditingId(null);
    setEditingStatus('active');
    setName('');
    setProjectId(options.data?.projects[0]?.projectId ?? '');
    setServiceIdentityId(
      options.data?.identities[0]?.serviceIdentityId ?? '',
    );
    const first = options.data?.workflows[0];
    setWorkflowId(first?.id ?? '');
    setWorkflowVersion(first?.version ?? '');
    setMaxBodyBytes('16384');
    setRateLimitPerMinute('60');
    setReplayWindowSeconds('300');
    pendingMapping.current = null;
    setMappingSeed((value) => value + 1);
    setActionError(null);
  };

  const run = async (label: string, task: () => Promise<unknown>) => {
    setActionError(null);
    setNotice(null);
    setSubmitting(true);
    try {
      await task();
      setNotice(label);
      endpoints.reload();
      onChanged();
    } catch (cause) {
      setActionError(errorMessage(cause));
    } finally {
      setSubmitting(false);
    }
  };

  const selectWorkflow = (key: string) => {
    const selected = (options.data?.workflows ?? []).find(
      (item) => `${item.id}@${item.version}` === key,
    );
    pendingMapping.current = null;
    setWorkflowId(selected?.id ?? '');
    setWorkflowVersion(selected?.version ?? '');
    setMappingSeed((value) => value + 1);
  };

  const updateRow = (inputName: string, patch: Partial<MappingRow>) => {
    setMappingRows((current) => {
      const fallback = defaultMappingRows([
        { name: inputName, required: false },
      ])[inputName];
      return {
        ...current,
        [inputName]: { ...(current[inputName] ?? fallback), ...patch },
      };
    });
  };

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!workflowInputs) {
      setActionError('Select a published workflow version and wait for its inputs.');
      return;
    }
    let inputMapping: { inputs: Record<string, unknown> };
    try {
      inputMapping = buildInputMapping(workflowInputs, mappingRows);
    } catch (cause) {
      setActionError(errorMessage(cause));
      return;
    }
    const payload = {
      name: name.trim(),
      projectId,
      workflowId,
      workflowVersion,
      serviceIdentityId,
      inputMapping,
      status: editingId ? editingStatus : ('active' as const),
      maxBodyBytes: Number(maxBodyBytes),
      rateLimitPerMinute: Number(rateLimitPerMinute),
      replayWindowSeconds: Number(replayWindowSeconds),
    };
    void run(
      editingId ? 'Inbound endpoint updated.' : 'Inbound endpoint created.',
      async () => {
        if (editingId) {
          await webhooksApi.updateInboundEndpoint(editingId, payload);
        } else {
          await webhooksApi.createInboundEndpoint(payload);
        }
        resetForm();
      },
    );
  };

  const beginEdit = (endpoint: WebhookInboundEndpoint) => {
    setActionError(null);
    setNotice(null);
    setEditingId(endpoint.endpointId);
    setEditingStatus(
      endpoint.status === 'disabled' ? 'disabled' : 'active',
    );
    setName(endpoint.name);
    setProjectId(endpoint.projectId);
    setWorkflowId(endpoint.workflowId);
    setWorkflowVersion(endpoint.workflowVersion);
    setServiceIdentityId(endpoint.serviceIdentityId);
    setMaxBodyBytes(String(endpoint.maxBodyBytes));
    setRateLimitPerMinute(String(endpoint.rateLimitPerMinute));
    setReplayWindowSeconds(String(endpoint.replayWindowSeconds));
    pendingMapping.current = endpoint.inputMapping;
    setMappingSeed((value) => value + 1);
  };

  const toggleStatus = (endpoint: WebhookInboundEndpoint) => {
    const disabling = endpoint.status === 'active';
    void run(
      disabling ? 'Inbound endpoint disabled.' : 'Inbound endpoint enabled.',
      () =>
        webhooksApi.updateInboundEndpoint(endpoint.endpointId, {
          status: disabling ? 'disabled' : 'active',
        }),
    );
  };

  const confirmDelete = async () => {
    if (!deleteTarget) {
      return;
    }
    setDeleting(true);
    await run('Inbound endpoint deleted.', async () => {
      await webhooksApi.deleteInboundEndpoint(deleteTarget.endpointId);
      if (editingId === deleteTarget.endpointId) {
        resetForm();
      }
      setDeleteTarget(null);
    });
    setDeleting(false);
  };

  const workflowChoices = [...(options.data?.workflows ?? [])];
  if (
    workflowKey &&
    !workflowChoices.some((item) => `${item.id}@${item.version}` === workflowKey)
  ) {
    workflowChoices.unshift({
      id: workflowId,
      version: workflowVersion,
      name: workflowId,
    } as (typeof workflowChoices)[number]);
  }

  return (
    <div className="webhook-panel">
      <section className="card" aria-labelledby="webhook-endpoint-form-title">
        <h2 id="webhook-endpoint-form-title">
          {editingId ? `Edit inbound endpoint ${name}` : 'Create inbound endpoint'}
        </h2>
        <p className="muted small">
          An inbound endpoint binds one active project, published workflow version,
          active service identity, closed input mapping and safety limits.
        </p>
        {notice && (
          <p role="status" className="small">
            {notice}
          </p>
        )}
        {actionError && <ErrorNotice message={actionError} />}
        {options.error && (
          <ErrorNotice error={options.error} onRetry={options.reload} />
        )}
        {options.busy && !options.data && (
          <LoadingState label="Loading endpoint options…" />
        )}
        <form
          aria-label={
            editingId ? 'Edit inbound endpoint form' : 'New inbound endpoint form'
          }
          onSubmit={submit}
        >
          <label className="field">
            <span>Endpoint name</span>
            <input
              value={name}
              maxLength={120}
              onChange={(event) => setName(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Project</span>
            <select
              value={projectId}
              onChange={(event) => setProjectId(event.target.value)}
              required
            >
              <option value="" disabled>
                Select a project
              </option>
              {(options.data?.projects ?? []).map((project) => (
                <option key={project.projectId} value={project.projectId}>
                  {project.name} ({project.projectId})
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Published workflow version</span>
            <select
              value={workflowKey}
              onChange={(event) => selectWorkflow(event.target.value)}
              required
            >
              <option value="" disabled>
                Select a published workflow version
              </option>
              {workflowChoices.map((item) => (
                <option
                  key={`${item.id}@${item.version}`}
                  value={`${item.id}@${item.version}`}
                >
                  {item.name} ({item.id} {item.version})
                </option>
              ))}
            </select>
          </label>
          {workflowLoading && (
            <LoadingState label="Loading workflow inputs…" />
          )}
          {workflowError && <ErrorNotice message={workflowError} />}
          <label className="field">
            <span>Service identity</span>
            <select
              value={serviceIdentityId}
              onChange={(event) => setServiceIdentityId(event.target.value)}
              required
            >
              <option value="" disabled>
                Select an active service identity
              </option>
              {(options.data?.identities ?? []).map((identity) => (
                <option
                  key={identity.serviceIdentityId}
                  value={identity.serviceIdentityId}
                >
                  {identity.name} ({identity.serviceIdentityId})
                </option>
              ))}
            </select>
          </label>
          <div className="webhook-bounds">
            <label className="field">
              <span>Max body bytes</span>
              <input
                type="number"
                min={256}
                max={1048576}
                value={maxBodyBytes}
                onChange={(event) => setMaxBodyBytes(event.target.value)}
                required
              />
            </label>
            <label className="field">
              <span>Rate limit per minute</span>
              <input
                type="number"
                min={1}
                max={600}
                value={rateLimitPerMinute}
                onChange={(event) => setRateLimitPerMinute(event.target.value)}
                required
              />
            </label>
            <label className="field">
              <span>Replay window seconds</span>
              <input
                type="number"
                min={30}
                max={86400}
                value={replayWindowSeconds}
                onChange={(event) =>
                  setReplayWindowSeconds(event.target.value)
                }
                required
              />
            </label>
          </div>
          <p className="muted small">
            Bounds: 256–1048576 body bytes, 1–600 requests per minute and
            30–86400 seconds replay window.
          </p>
          {workflowInputs && (
            <fieldset className="webhook-fieldset">
              <legend>Input mapping</legend>
              <p className="muted small">
                Map each declared workflow input from one request body JSON
                Pointer or one constant scalar. No expressions, headers, URLs or
                secrets are allowed.
              </p>
              {workflowInputs.length === 0 && (
                <p className="muted small">
                  This workflow declares no inputs.
                </p>
              )}
              {workflowInputs.map((input) => {
                const row =
                  mappingRows[input.name] ??
                  defaultMappingRows([input])[input.name];
                return (
                  <div key={input.name} className="webhook-mapping-row">
                    <div>
                      <code>{input.name}</code>{' '}
                      <span className="muted small">
                        ({input.required ? 'required' : 'optional'})
                      </span>
                      {input.description && (
                        <span className="muted small"> · {input.description}</span>
                      )}
                    </div>
                    <label className="field">
                      <span>Mapping source for {input.name}</span>
                      <select
                        value={row.source}
                        onChange={(event) =>
                          updateRow(input.name, {
                            source: event.target.value as MappingSource,
                            path: row.path || `/${input.name}`,
                          })
                        }
                      >
                        {!input.required && (
                          <option value="none">Not mapped</option>
                        )}
                        <option value="body">Body JSON Pointer</option>
                        <option value="constant">Constant</option>
                      </select>
                    </label>
                    {row.source === 'body' && (
                      <label className="field">
                        <span>JSON Pointer for {input.name}</span>
                        <input
                          value={row.path}
                          placeholder={`/${input.name}`}
                          onChange={(event) =>
                            updateRow(input.name, { path: event.target.value })
                          }
                          required
                        />
                      </label>
                    )}
                    {row.source === 'constant' && (
                      <>
                        <label className="field">
                          <span>Constant type for {input.name}</span>
                          <select
                            value={row.constantType}
                            onChange={(event) =>
                              updateRow(input.name, {
                                constantType: event.target
                                  .value as MappingRow['constantType'],
                                constantValue:
                                  event.target.value === 'boolean'
                                    ? 'true'
                                    : row.constantValue,
                              })
                            }
                          >
                            <option value="string">Text</option>
                            <option value="number">Number</option>
                            <option value="boolean">Boolean</option>
                          </select>
                        </label>
                        {row.constantType === 'boolean' ? (
                          <label className="field">
                            <span>Constant value for {input.name}</span>
                            <select
                              value={row.constantValue}
                              onChange={(event) =>
                                updateRow(input.name, {
                                  constantValue: event.target.value,
                                })
                              }
                            >
                              <option value="true">true</option>
                              <option value="false">false</option>
                            </select>
                          </label>
                        ) : (
                          <label className="field">
                            <span>Constant value for {input.name}</span>
                            <input
                              type={
                                row.constantType === 'number' ? 'number' : 'text'
                              }
                              value={row.constantValue}
                              maxLength={512}
                              onChange={(event) =>
                                updateRow(input.name, {
                                  constantValue: event.target.value,
                                })
                              }
                            />
                          </label>
                        )}
                      </>
                    )}
                  </div>
                );
              })}
            </fieldset>
          )}
          <div className="actions">
            <button
              type="submit"
              disabled={
                submitting || !options.data || workflowLoading || !workflowInputs
              }
            >
              {editingId ? 'Save inbound endpoint' : 'Create inbound endpoint'}
            </button>
            {editingId && (
              <button
                type="button"
                disabled={submitting}
                onClick={() => resetForm()}
              >
                Cancel edit
              </button>
            )}
          </div>
        </form>
      </section>

      <section aria-labelledby="webhook-endpoint-list">
        <h2 id="webhook-endpoint-list">Inbound endpoints</h2>
        {endpoints.busy && !endpoints.data && (
          <LoadingState label="Loading inbound endpoints…" />
        )}
        {endpoints.error && (
          <ErrorNotice error={endpoints.error} onRetry={endpoints.reload} />
        )}
        {endpoints.data && endpoints.data.items.length === 0 && (
          <EmptyState>No inbound webhook endpoints yet.</EmptyState>
        )}
        {endpoints.data && endpoints.data.items.length > 0 && (
          <ul className="webhook-list">
            {endpoints.data.items.map((endpoint) => (
              <li key={endpoint.endpointId} className="card webhook-card">
                <div className="webhook-card-head">
                  <h3>{endpoint.name}</h3>
                  <StatusBadge status={endpoint.status} />
                </div>
                <dl className="facts">
                  <dt>Endpoint ID</dt>
                  <dd>
                    <code>{endpoint.endpointId}</code>
                  </dd>
                  <dt>Project</dt>
                  <dd>{endpoint.projectId}</dd>
                  <dt>Workflow</dt>
                  <dd>
                    {endpoint.workflowId}@{endpoint.workflowVersion}
                  </dd>
                  <dt>Service identity</dt>
                  <dd>
                    <code>{endpoint.serviceIdentityId}</code>
                  </dd>
                  <dt>Bounds</dt>
                  <dd>
                    {endpoint.maxBodyBytes} bytes · {endpoint.rateLimitPerMinute}{' '}
                    requests/min · {endpoint.replayWindowSeconds}s replay window
                  </dd>
                  <dt>Secret updated</dt>
                  <dd>{when(endpoint.secretUpdatedAt)}</dd>
                  <dt>Version</dt>
                  <dd>{endpoint.version}</dd>
                  <dt>Updated</dt>
                  <dd>{when(endpoint.updatedAt)}</dd>
                </dl>
                <label className="field">
                  <span>Receiver route for {endpoint.name}</span>
                  <input
                    readOnly
                    value={`/api/webhooks/inbound/${endpoint.endpointId}`}
                    onFocus={(event) => event.target.select()}
                  />
                </label>
                <details>
                  <summary>Input mapping for {endpoint.name}</summary>
                  <pre>{JSON.stringify(endpoint.inputMapping, null, 2)}</pre>
                </details>
                <div className="actions">
                  <button
                    type="button"
                    aria-label={`Edit ${endpoint.name}`}
                    onClick={() => beginEdit(endpoint)}
                    disabled={submitting}
                  >
                    Edit
                  </button>
                  <button
                    type="button"
                    aria-label={`${
                      endpoint.status === 'active' ? 'Disable' : 'Enable'
                    } ${endpoint.name}`}
                    onClick={() => toggleStatus(endpoint)}
                    disabled={submitting}
                  >
                    {endpoint.status === 'active' ? 'Disable' : 'Enable'}
                  </button>
                  <button
                    type="button"
                    className="danger"
                    aria-label={`Delete ${endpoint.name}`}
                    onClick={() => setDeleteTarget(endpoint)}
                    disabled={submitting}
                  >
                    Delete
                  </button>
                </div>
                <WebhookSecretControls
                  kind="endpoint"
                  webhookId={endpoint.endpointId}
                  name={endpoint.name}
                  onChanged={() => {
                    endpoints.reload();
                    onChanged();
                  }}
                />
              </li>
            ))}
          </ul>
        )}
      </section>

      <ConfirmDialog
        open={deleteTarget !== null}
        title="Delete inbound endpoint?"
        confirmLabel="Delete inbound endpoint"
        danger
        busy={deleting}
        onConfirm={() => void confirmDelete()}
        onCancel={() => setDeleteTarget(null)}
      >
        Delete {deleteTarget?.name}? Its vault secret is removed and the public
        receiver route stops accepting events.
      </ConfirmDialog>
    </div>
  );
}
