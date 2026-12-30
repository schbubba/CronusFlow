import type { FormEvent } from 'react';
import { ErrorNotice, LoadingState } from '../shared/Feedback';
import {
  defaultMappingRows,
  type MappingRow,
  type MappingSource,
  type WorkflowInput,
} from './webhookMapping';

export interface InboundEndpointWorkflowChoice {
  id: string;
  version: string;
  name: string;
}

export function InboundEndpointForm({
  editingId,
  name,
  onNameChange,
  projectId,
  onProjectChange,
  workflowKey,
  workflowChoices,
  onWorkflowChange,
  workflowLoading,
  workflowError,
  projects,
  serviceIdentityId,
  onServiceIdentityChange,
  identities,
  maxBodyBytes,
  onMaxBodyBytesChange,
  rateLimitPerMinute,
  onRateLimitPerMinuteChange,
  replayWindowSeconds,
  onReplayWindowSecondsChange,
  workflowInputs,
  mappingRows,
  onUpdateRow,
  submitting,
  optionsReady,
  onSubmit,
  onReset,
}: {
  editingId: string | null;
  name: string;
  onNameChange: (value: string) => void;
  projectId: string;
  onProjectChange: (value: string) => void;
  workflowKey: string;
  workflowChoices: InboundEndpointWorkflowChoice[];
  onWorkflowChange: (key: string) => void;
  workflowLoading: boolean;
  workflowError: string | null;
  projects: Array<{ projectId: string; name: string }>;
  serviceIdentityId: string;
  onServiceIdentityChange: (value: string) => void;
  identities: Array<{ serviceIdentityId: string; name: string }>;
  maxBodyBytes: string;
  onMaxBodyBytesChange: (value: string) => void;
  rateLimitPerMinute: string;
  onRateLimitPerMinuteChange: (value: string) => void;
  replayWindowSeconds: string;
  onReplayWindowSecondsChange: (value: string) => void;
  workflowInputs: WorkflowInput[] | null;
  mappingRows: Record<string, MappingRow>;
  onUpdateRow: (inputName: string, patch: Partial<MappingRow>) => void;
  submitting: boolean;
  optionsReady: boolean;
  onSubmit: (event: FormEvent) => void;
  onReset: () => void;
}) {
  return (
    <form
      aria-label={
        editingId ? 'Edit inbound endpoint form' : 'New inbound endpoint form'
      }
      onSubmit={onSubmit}
    >
      <label className="field">
        <span>Endpoint name</span>
        <input
          value={name}
          maxLength={120}
          onChange={(event) => onNameChange(event.target.value)}
          required
        />
      </label>
      <label className="field">
        <span>Project</span>
        <select
          value={projectId}
          onChange={(event) => onProjectChange(event.target.value)}
          required
        >
          <option value="" disabled>
            Select a project
          </option>
          {projects.map((project) => (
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
          onChange={(event) => onWorkflowChange(event.target.value)}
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
          onChange={(event) => onServiceIdentityChange(event.target.value)}
          required
        >
          <option value="" disabled>
            Select an active service identity
          </option>
          {identities.map((identity) => (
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
            onChange={(event) => onMaxBodyBytesChange(event.target.value)}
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
            onChange={(event) => onRateLimitPerMinuteChange(event.target.value)}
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
              onReplayWindowSecondsChange(event.target.value)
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
                      onUpdateRow(input.name, {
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
                        onUpdateRow(input.name, { path: event.target.value })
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
                          onUpdateRow(input.name, {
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
                            onUpdateRow(input.name, {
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
                            onUpdateRow(input.name, {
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
            submitting || !optionsReady || workflowLoading || !workflowInputs
          }
        >
          {editingId ? 'Save inbound endpoint' : 'Create inbound endpoint'}
        </button>
        {editingId && (
          <button
            type="button"
            disabled={submitting}
            onClick={() => onReset()}
          >
            Cancel edit
          </button>
        )}
      </div>
    </form>
  );
}
