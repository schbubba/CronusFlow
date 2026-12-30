import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  api,
  type ArtifactFamily,
  type ProjectDeliverableTarget,
  type WorkflowDetail,
  type WorkflowRunSummary,
} from '../../api/client';
import {
  projectDeliverableRows,
  uniqueProjectWorkflows,
  workflowKey,
  workflowOutputs,
} from '../../lib/deliverables';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import { DeliverableList } from '../shared/DeliverableList';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../shared/Feedback';
import { TargetControl } from './ProjectDeliverableTargetControl';
import {
  sortTargets,
  targetKey,
  workflowSignature,
} from './projectDeliverablesModel';

export function ProjectDeliverables({
  projectId,
  projectStatus,
  runs,
  artifacts,
}: {
  projectId: string;
  projectStatus: string;
  runs: WorkflowRunSummary[];
  artifacts: ArtifactFamily[];
}) {
  const { scopes, can } = useSessionPermissions();
  const canWrite =
    scopes !== null &&
    can('project.update', 'run') &&
    projectStatus === 'active';
  const [workflows, setWorkflows] = useState<WorkflowDetail[] | null>(null);
  const [targets, setTargets] = useState<ProjectDeliverableTarget[]>([]);
  const [error, setError] = useState<ErrorState | null>(null);
  const [targetError, setTargetError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(false);
  const [reloadToken, setReloadToken] = useState(0);
  const [targetReloadToken, setTargetReloadToken] = useState(0);
  const [addingTarget, setAddingTarget] = useState(false);
  const [catalogLoading, setCatalogLoading] = useState(false);
  const [catalogOutputs, setCatalogOutputs] = useState<
    Array<{
      key: string;
      workflowId: string;
      workflowVersion: string;
      workflowName: string;
      outputName: string;
    }>
  >([]);
  const [selectedOutputKey, setSelectedOutputKey] = useState('');
  const [newTargetDate, setNewTargetDate] = useState('');
  const [newTargetZone, setNewTargetZone] = useState('');
  const [catalogError, setCatalogError] = useState<ErrorState | null>(null);
  const signature = useMemo(
    () => workflowSignature(runs, targets),
    [runs, targets],
  );

  useEffect(() => {
    let active = true;
    setTargetError(null);
    api
      .listProjectDeliverableTargets(projectId)
      .then((records) => {
        if (active) {
          setTargets(sortTargets(records));
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setTargetError(
            errorState(cause, () =>
              setTargetReloadToken((value) => value + 1),
            ),
          );
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, targetReloadToken]);

  useEffect(() => {
    let active = true;
    if (signature === '') {
      setWorkflows([]);
      setError(null);
      setLoading(false);
      return undefined;
    }
    const refs = new Map<string, { workflowId: string; workflowVersion: string }>();
    for (const item of uniqueProjectWorkflows(runs)) {
      refs.set(workflowKey(item.workflowId, item.workflowVersion), item);
    }
    for (const target of targets) {
      refs.set(workflowKey(target.workflowId, target.workflowVersion), {
        workflowId: target.workflowId,
        workflowVersion: target.workflowVersion,
      });
    }
    setLoading(true);
    setError(null);
    Promise.all(
      [...refs.values()].map((item) =>
        api
          .getWorkflow(item.workflowId, item.workflowVersion)
          .catch(() => null),
      ),
    )
      .then((details) => {
        if (active) {
          setWorkflows(
            details.filter(
              (detail): detail is WorkflowDetail =>
                detail !== null && Array.isArray(detail.outputs),
            ),
          );
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setError(errorState(cause, () => setReloadToken((value) => value + 1)));
        }
      })
      .finally(() => {
        if (active) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, signature, runs, targetReloadToken, reloadToken]);

  const openTargetPicker = async () => {
    setAddingTarget(true);
    setCatalogError(null);
    setSelectedOutputKey('');
    setNewTargetDate('');
    setNewTargetZone('');
    setCatalogLoading(true);
    try {
      const listed = await api.listWorkflows();
      const details = await Promise.all(
        listed.packages.map((item) =>
          api.getWorkflow(item.id, item.version).catch(() => null),
        ),
      );
      const targeted = new Set(
        targets.map((target) =>
          targetKey(target.workflowId, target.workflowVersion, target.outputName),
        ),
      );
      const outputs = details
        .filter((detail): detail is WorkflowDetail => detail !== null)
        .flatMap((detail) =>
          workflowOutputs(detail)
            .filter(
              (output) =>
                !targeted.has(
                  targetKey(detail.id, detail.version, output.name),
                ),
            )
            .map((output) => ({
              key: targetKey(detail.id, detail.version, output.name),
              workflowId: detail.id,
              workflowVersion: detail.version,
              workflowName: detail.name,
              outputName: output.name,
            })),
        );
      setCatalogOutputs(outputs);
      setSelectedOutputKey(outputs[0]?.key ?? '');
    } catch (cause) {
      setCatalogError(errorState(cause, () => void openTargetPicker()));
    } finally {
      setCatalogLoading(false);
    }
  };

  const addTarget = async () => {
    const selected = catalogOutputs.find((item) => item.key === selectedOutputKey);
    if (!selected) {
      return;
    }
    setCatalogError(null);
    try {
      const result = await api.createProjectDeliverableTarget(projectId, {
        workflowId: selected.workflowId,
        workflowVersion: selected.workflowVersion,
        outputName: selected.outputName,
        targetDate: newTargetDate,
        timeZone: newTargetZone.trim() ? newTargetZone.trim() : null,
      });
      if (result.record) {
        setTargets((current) =>
          sortTargets([
            ...current.filter(
              (item) =>
                item.deliverableTargetId !==
                result.record!.deliverableTargetId,
            ),
            result.record!,
          ]),
        );
      }
      setAddingTarget(false);
    } catch (cause) {
      setCatalogError(errorState(cause));
    }
  };

  const saveTarget = (record: ProjectDeliverableTarget) => {
    setTargets((current) =>
      sortTargets([
        ...current.filter(
          (item) => item.deliverableTargetId !== record.deliverableTargetId,
        ),
        record,
      ]),
    );
  };

  const clearTarget = (targetId: string) => {
    setTargets((current) =>
      current.filter((item) => item.deliverableTargetId !== targetId),
    );
  };

  const targetFor = (
    workflowId: string,
    workflowVersion: string,
    outputName: string,
  ) =>
    targets.find(
      (target) =>
        target.workflowId === workflowId &&
        target.workflowVersion === workflowVersion &&
        target.outputName === outputName,
    );

  const reportingLink = (
    <p className="muted small">
      <Link to={`/projects/${encodeURIComponent(projectId)}#project-reports`}>
        Open project reports
      </Link>
    </p>
  );

  if (loading && workflows === null && error === null) {
    return (
      <div className="project-deliverables">
        {reportingLink}
        <LoadingState label="Loading project deliverables…" />
      </div>
    );
  }

  const resolved = workflows ?? [];
  const resolvedKeys = new Set(
    resolved.map((workflow) => workflowKey(workflow.id, workflow.version)),
  );
  const unresolvedTargets = targets.filter(
    (target) =>
      !resolvedKeys.has(workflowKey(target.workflowId, target.workflowVersion)),
  );
  const empty =
    resolved.length === 0 &&
    targets.length === 0 &&
    runs.length === 0 &&
    !loading;

  return (
    <div className="project-deliverables" aria-busy={loading}>
      {reportingLink}
      {error !== null && <ErrorNotice error={error} />}
      {targetError !== null && <ErrorNotice error={targetError} />}
      {canWrite && (
        <div className="actions deliverable-target-actions">
          {!addingTarget && (
            <button type="button" onClick={() => void openTargetPicker()}>
              Add target
            </button>
          )}
        </div>
      )}
      {addingTarget && (
        <form
          className="deliverable-target-add"
          aria-busy={catalogLoading}
          onSubmit={(event) => {
            event.preventDefault();
            void addTarget();
          }}
        >
          <h3>Add target</h3>
          {catalogError !== null && <ErrorNotice error={catalogError} />}
          {catalogLoading ? (
            <LoadingState label="Loading workflow outputs…" />
          ) : catalogOutputs.length === 0 ? (
            <p className="muted small">
              No untargeted declared workflow outputs are available.
            </p>
          ) : (
            <>
              <label className="field">
                <span>Workflow output</span>
                <select
                  value={selectedOutputKey}
                  onChange={(event) => setSelectedOutputKey(event.target.value)}
                >
                  {catalogOutputs.map((item) => (
                    <option key={item.key} value={item.key}>
                      {item.workflowName} {item.workflowId}@{item.workflowVersion}
                      {' · '}
                      {item.outputName}
                    </option>
                  ))}
                </select>
              </label>
              <label className="field">
                <span>New target date</span>
                <input
                  type="date"
                  required
                  value={newTargetDate}
                  onChange={(event) => setNewTargetDate(event.target.value)}
                />
              </label>
              <label className="field">
                <span>New target time zone</span>
                <input
                  maxLength={64}
                  placeholder="Organization default"
                  value={newTargetZone}
                  onChange={(event) => setNewTargetZone(event.target.value)}
                />
              </label>
              <div className="actions">
                <button type="submit">Save new target</button>
              </div>
            </>
          )}
          <div className="actions">
            <button type="button" onClick={() => setAddingTarget(false)}>
              Cancel add target
            </button>
          </div>
        </form>
      )}
      {empty && (
        <EmptyState>
          No workflow runs yet. Add a target to plan a deliverable date before
          the first run.
        </EmptyState>
      )}
      {resolved.map((workflow) => {
        const rows = projectDeliverableRows(workflow, artifacts, runs);
        return (
          <section
            key={workflowKey(workflow.id, workflow.version)}
            className="deliverable-workflow"
          >
            <h3>
              {workflow.name} {workflow.id}@{workflow.version}
            </h3>
            {workflowOutputs(workflow).length === 0 ? (
              <p className="muted small">
                This workflow declares no final deliverables.
              </p>
            ) : (
              <DeliverableList
                projectId={projectId}
                rows={rows}
                renderRowExtra={(row) => {
                  const target = targetFor(
                    workflow.id,
                    workflow.version,
                    row.name,
                  );
                  return (
                    <TargetControl
                      key={`${target?.deliverableTargetId ?? 'none'}:${
                        target?.version ?? 0
                      }`}
                      projectId={projectId}
                      workflowId={workflow.id}
                      workflowVersion={workflow.version}
                      outputName={row.name}
                      target={target}
                      canWrite={canWrite}
                      onSaved={saveTarget}
                      onCleared={clearTarget}
                    />
                  );
                }}
              />
            )}
          </section>
        );
      })}
      {unresolvedTargets.map((target) => (
        <section
          key={target.deliverableTargetId}
          className="deliverable-workflow deliverable-workflow-unavailable"
        >
          <h3>
            {target.outputName}{' '}
            <span className="muted small">
              {target.workflowId}@{target.workflowVersion} · workflow package
              unavailable
            </span>
          </h3>
          <TargetControl
            key={`${target.deliverableTargetId}:${target.version}`}
            projectId={projectId}
            workflowId={target.workflowId}
            workflowVersion={target.workflowVersion}
            outputName={target.outputName}
            target={target}
            canWrite={canWrite}
            onSaved={saveTarget}
            onCleared={clearTarget}
          />
        </section>
      ))}
    </div>
  );
}
