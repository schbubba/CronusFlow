import type {
  ProjectDeliverableTarget,
  WorkflowRunSummary,
} from '../../api/client';
import { uniqueProjectWorkflows, workflowKey } from '../../lib/deliverables';

export function workflowSignature(
  runs: WorkflowRunSummary[],
  targets: ProjectDeliverableTarget[],
) {
  const keys = new Set(
    uniqueProjectWorkflows(runs).map((item) =>
      workflowKey(item.workflowId, item.workflowVersion),
    ),
  );
  for (const target of targets) {
    keys.add(workflowKey(target.workflowId, target.workflowVersion));
  }
  return [...keys].sort().join('|');
}

export function targetKey(
  workflowId: string,
  workflowVersion: string,
  outputName: string,
) {
  return `${workflowId}@${workflowVersion}:${outputName}`;
}

export function sortTargets(records: ProjectDeliverableTarget[]) {
  return [...records].sort(
    (left, right) =>
      left.targetDate.localeCompare(right.targetDate) ||
      left.deliverableTargetId.localeCompare(right.deliverableTargetId),
  );
}
