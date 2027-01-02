import { BusyButton, EmptyState } from '../components/shared/Feedback';
import { humanLabel } from '../components/workforce/shared';
import type { WorkforceAgentsController } from './workforceAgentsController';

export function WorkforceAgentDefinitionsSection({
  controller,
}: {
  controller: WorkforceAgentsController;
}) {
  const {
    definitions,
    canManage,
    busy,
    definitionKey,
    setDefinitionKey,
    definitionName,
    setDefinitionName,
    definitionPurpose,
    setDefinitionPurpose,
    definitionVersion,
    setDefinitionVersion,
    createDefinition,
    transitionDefinition,
  } = controller;

  return (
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
  );
}
