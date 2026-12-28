export const triggerKindLabels: Record<string, string> = {
  operations_rule: 'Operations rule trigger',
  workflow_step: 'Workflow step trigger',
};

export const sourceTypeLabels: Record<string, string> = {
  operations_rule: 'Operations rule',
  workflow_run: 'Workflow run',
};

export const cancelReasonLabels: Record<string, string> = {
  user_request: 'User request',
  authority_changed: 'Reporting authority changed',
  duplicate_trigger: 'Duplicate trigger',
  workflow_cancelled: 'Workflow cancelled',
  operator_maintenance: 'Operator maintenance',
};
