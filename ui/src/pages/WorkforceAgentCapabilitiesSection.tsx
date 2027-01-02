import { BusyButton, EmptyState } from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import type { WorkforceAgentsController } from './workforceAgentsController';

export function WorkforceAgentCapabilitiesSection({
  controller,
}: {
  controller: WorkforceAgentsController;
}) {
  const {
    selectedAgent,
    capabilities,
    canManage,
    busy,
    removeCapability,
    capabilityCode,
    setCapabilityCode,
    addCapability,
    lifecycleEvents,
  } = controller;

  if (!selectedAgent) {
    return null;
  }

  return (
    <>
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
    </>
  );
}
