import { BusyButton, EmptyState, LoadingState } from '../../components/shared/Feedback';
import { humanLabel } from '../../components/workforce/shared';
import type { WorkforcePositionsModel } from './useWorkforcePositionsActions';

export function WorkforcePositionsJobDefinitionsSection({
  model,
}: {
  model: WorkforcePositionsModel;
}) {
  const {
    jobDefinitions,
    canManage,
    busy,
    jobCode,
    setJobCode,
    jobFamily,
    setJobFamily,
    createJobDefinition,
    selectedJobDefinitionId,
    setSelectedJobDefinitionId,
    versionsLoading,
    versions,
    publishVersion,
    createJobVersion,
    versionNo,
    setVersionNo,
    versionTitle,
    setVersionTitle,
    versionLevel,
    setVersionLevel,
    versionEffectiveFrom,
    setVersionEffectiveFrom,
    versionSummary,
    setVersionSummary,
    versionDuties,
    setVersionDuties,
  } = model;

  return (
    <section className="card" aria-labelledby="job-definitions-heading">
      <h2 id="job-definitions-heading">Job definitions</h2>
      <p className="muted">
        Job definitions and versions describe the work. Publish an
        active version before creating a position.
      </p>
      {canManage && (
        <form
          className="form-grid"
          aria-label="Create job definition"
          onSubmit={(event) => void createJobDefinition(event)}
        >
          <label className="field">
            <span>Job code</span>
            <input
              required
              value={jobCode}
              onChange={(event) => setJobCode(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Job family</span>
            <input
              value={jobFamily}
              onChange={(event) => setJobFamily(event.target.value)}
            />
          </label>
          <div className="actions">
            <BusyButton busy={busy} type="submit">
              Create job definition
            </BusyButton>
          </div>
        </form>
      )}

      {jobDefinitions.length === 0 ? (
        <EmptyState>No job definitions are recorded.</EmptyState>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th scope="col">Code</th>
                <th scope="col">Family</th>
                <th scope="col">Status</th>
                <th scope="col">Actions</th>
              </tr>
            </thead>
            <tbody>
              {jobDefinitions.map((definition) => (
                <tr key={definition.jobDefinitionId}>
                  <th scope="row">
                    <code>{definition.code}</code>
                  </th>
                  <td>{definition.jobFamily ?? '—'}</td>
                  <td>
                    <span className="badge">
                      {humanLabel(definition.status)}
                    </span>
                  </td>
                  <td>
                    <button
                      type="button"
                      aria-pressed={
                        definition.jobDefinitionId ===
                        selectedJobDefinitionId
                      }
                      aria-label={`View versions for ${definition.code}`}
                      onClick={() =>
                        setSelectedJobDefinitionId(
                          definition.jobDefinitionId,
                        )
                      }
                    >
                      Versions
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {selectedJobDefinitionId && (
        <section aria-labelledby="job-versions-heading">
          <h3 id="job-versions-heading">Versions</h3>
          {versionsLoading ? (
            <LoadingState label="Loading job versions…" />
          ) : versions.length === 0 ? (
            <EmptyState>No versions for this definition.</EmptyState>
          ) : (
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th scope="col">Version</th>
                    <th scope="col">Title</th>
                    <th scope="col">Effective</th>
                    <th scope="col">Status</th>
                    <th scope="col">Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {versions.map((version) => (
                    <tr key={version.jobVersionId}>
                      <td>{version.versionNo}</td>
                      <th scope="row">{version.title}</th>
                      <td>
                        {version.effectiveFrom} to{' '}
                        {version.effectiveTo ?? 'open-ended'}
                      </td>
                      <td>
                        <span className="badge">
                          {humanLabel(version.status)}
                        </span>
                      </td>
                      <td>
                        {canManage && version.status === 'draft' && (
                          <button
                            type="button"
                            disabled={busy}
                            aria-label={`Publish version ${version.versionNo} of ${version.title}`}
                            onClick={() => void publishVersion(version)}
                          >
                            Publish
                          </button>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {canManage && (
            <form
              className="form-grid"
              aria-label="Create job version"
              onSubmit={(event) => void createJobVersion(event)}
            >
              <label className="field">
                <span>Version number</span>
                <input
                  required
                  type="number"
                  min="1"
                  value={versionNo}
                  onChange={(event) => setVersionNo(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Version title</span>
                <input
                  required
                  value={versionTitle}
                  onChange={(event) => setVersionTitle(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Version level</span>
                <input
                  value={versionLevel}
                  onChange={(event) => setVersionLevel(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Version effective from</span>
                <input
                  required
                  type="date"
                  value={versionEffectiveFrom}
                  onChange={(event) =>
                    setVersionEffectiveFrom(event.target.value)
                  }
                />
              </label>
              <label className="field">
                <span>Summary</span>
                <input
                  value={versionSummary}
                  onChange={(event) => setVersionSummary(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Duties (one per line)</span>
                <textarea
                  rows={2}
                  value={versionDuties}
                  onChange={(event) => setVersionDuties(event.target.value)}
                />
              </label>
              <div className="actions">
                <BusyButton busy={busy} type="submit">
                  Create version
                </BusyButton>
              </div>
            </form>
          )}
        </section>
      )}
    </section>
  );
}
