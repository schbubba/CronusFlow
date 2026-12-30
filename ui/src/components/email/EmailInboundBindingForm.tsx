import type { EmailConnection } from '../../api/emailApi';

export type EmailInboundBindingFormState = {
  connectionId: string;
  name: string;
  projectId: string;
  workflowId: string;
  workflowVersion: string;
  serviceIdentityId: string;
  inputMapping: string;
  senderAllowlist: string;
  senderAuthPolicy: string;
  maxMessageBytes: string;
  maxMessagesPerPoll: string;
  processingIntervalSeconds: string;
};

export function EmailInboundBindingForm({
  connections,
  newBinding,
  onChange,
  onSubmit,
  busy,
}: {
  connections: EmailConnection[];
  newBinding: EmailInboundBindingFormState;
  onChange: (
    updater: (current: EmailInboundBindingFormState) => EmailInboundBindingFormState,
  ) => void;
  onSubmit: () => void;
  busy: boolean;
}) {
  return (
    <form
      aria-label="Create inbound binding"
      onSubmit={(event) => {
        event.preventDefault();
        onSubmit();
      }}
    >
      <label>
        Connection
        <select
          aria-label="Binding connection"
          value={newBinding.connectionId}
          onChange={(event) =>
            onChange((current) => ({ ...current, connectionId: event.target.value }))
          }
        >
          <option value="">Select connection</option>
          {connections
            .filter((connection) => connection.status === 'active')
            .map((connection) => (
              <option key={connection.connectionId} value={connection.connectionId}>
                {connection.name} {connection.accountLabel ? `(${connection.accountLabel})` : ''}
              </option>
            ))}
        </select>
      </label>
      <label>
        Name
        <input
          aria-label="Binding name"
          value={newBinding.name}
          onChange={(event) =>
            onChange((current) => ({ ...current, name: event.target.value }))
          }
          required
        />
      </label>
      <label>
        Project id
        <input
          aria-label="Binding project id"
          value={newBinding.projectId}
          onChange={(event) =>
            onChange((current) => ({ ...current, projectId: event.target.value }))
          }
          required
        />
      </label>
      <label>
        Workflow id
        <input
          aria-label="Binding workflow id"
          value={newBinding.workflowId}
          onChange={(event) =>
            onChange((current) => ({ ...current, workflowId: event.target.value }))
          }
          required
        />
      </label>
      <label>
        Workflow version
        <input
          aria-label="Binding workflow version"
          value={newBinding.workflowVersion}
          onChange={(event) =>
            onChange((current) => ({ ...current, workflowVersion: event.target.value }))
          }
          required
        />
      </label>
      <label>
        Service identity id
        <input
          aria-label="Binding service identity id"
          value={newBinding.serviceIdentityId}
          onChange={(event) =>
            onChange((current) => ({ ...current, serviceIdentityId: event.target.value }))
          }
          required
        />
      </label>
      <label>
        Sender authentication policy
        <select
          aria-label="Binding sender authentication policy"
          value={newBinding.senderAuthPolicy}
          onChange={(event) =>
            onChange((current) => ({ ...current, senderAuthPolicy: event.target.value }))
          }
        >
          <option value="provider_authenticated">provider_authenticated</option>
          <option value="trusted_relay">trusted_relay</option>
          <option value="spf_dkim_dmarc">spf_dkim_dmarc</option>
        </select>
      </label>
      <label>
        Sender allowlist (comma or newline separated)
        <textarea
          aria-label="Binding sender allowlist"
          value={newBinding.senderAllowlist}
          onChange={(event) =>
            onChange((current) => ({ ...current, senderAllowlist: event.target.value }))
          }
          required
        />
      </label>
      <label>
        Input mapping JSON
        <textarea
          aria-label="Binding input mapping"
          value={newBinding.inputMapping}
          onChange={(event) =>
            onChange((current) => ({ ...current, inputMapping: event.target.value }))
          }
          required
        />
      </label>
      <label>
        Max message bytes
        <input
          aria-label="Binding max message bytes"
          type="number"
          min={262144}
          max={1048576}
          value={newBinding.maxMessageBytes}
          onChange={(event) =>
            onChange((current) => ({ ...current, maxMessageBytes: event.target.value }))
          }
        />
      </label>
      <label>
        Max messages per poll
        <input
          aria-label="Binding max messages per poll"
          type="number"
          min={1}
          max={50}
          value={newBinding.maxMessagesPerPoll}
          onChange={(event) =>
            onChange((current) => ({ ...current, maxMessagesPerPoll: event.target.value }))
          }
        />
      </label>
      <label>
        Processing interval seconds
        <input
          aria-label="Binding processing interval seconds"
          type="number"
          min={60}
          max={3600}
          value={newBinding.processingIntervalSeconds}
          onChange={(event) =>
            onChange((current) => ({
              ...current,
              processingIntervalSeconds: event.target.value,
            }))
          }
        />
      </label>
      <button type="submit" disabled={busy}>
        Create binding
      </button>
    </form>
  );
}
