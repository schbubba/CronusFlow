import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api } from '../../api/client';
import {
  webhooksApi,
  type WebhookInboundEndpoint,
} from '../../api/webhooksApi';
import { errorMessage, when } from '../../lib/format';
import { useAsyncLoad } from '../../hooks/useAsyncLoad';
import { loadOrganizationProjects } from '../../pages/organizations/organizationProjects';
import { ConfirmDialog } from '../shared/ConfirmDialog';
import { EmptyState, ErrorNotice, LoadingState } from '../shared/Feedback';
import { StatusBadge } from '../shared/StatusBadge';
import {
  buildInputMapping,
  defaultMappingRows,
  mappingRowsFromInput,
  type MappingRow,
  type WorkflowInput,
} from './webhookMapping';
import { InboundEndpointForm } from './InboundEndpointForm';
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
        <InboundEndpointForm
          editingId={editingId}
          name={name}
          onNameChange={setName}
          projectId={projectId}
          onProjectChange={setProjectId}
          workflowKey={workflowKey}
          workflowChoices={workflowChoices}
          onWorkflowChange={selectWorkflow}
          workflowLoading={workflowLoading}
          workflowError={workflowError}
          projects={options.data?.projects ?? []}
          serviceIdentityId={serviceIdentityId}
          onServiceIdentityChange={setServiceIdentityId}
          identities={options.data?.identities ?? []}
          maxBodyBytes={maxBodyBytes}
          onMaxBodyBytesChange={setMaxBodyBytes}
          rateLimitPerMinute={rateLimitPerMinute}
          onRateLimitPerMinuteChange={setRateLimitPerMinute}
          replayWindowSeconds={replayWindowSeconds}
          onReplayWindowSecondsChange={setReplayWindowSeconds}
          workflowInputs={workflowInputs}
          mappingRows={mappingRows}
          onUpdateRow={updateRow}
          submitting={submitting}
          optionsReady={Boolean(options.data)}
          onSubmit={submit}
          onReset={resetForm}
        />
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
