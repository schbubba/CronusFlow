import { request } from './http';

const orgPath = (organizationId: string) =>
  `/api/organizations/${encodeURIComponent(organizationId)}`;

export interface OrganizationTemplate {
  templateId: string;
  ownerOrganizationId: string | null;
  key: string;
  name: string;
  description: string | null;
  visibility: string;
  status: string;
  latestPublishedVersionNo: number;
  createdAt: string;
  updatedAt: string;
  rowVersion: number;
}

export interface OrganizationTemplateVersion {
  templateVersionId: string;
  templateId: string;
  versionNo: number;
  status: string;
  changelog: string | null;
  contentHash: string | null;
  publishedAt: string | null;
  publishedByPrincipalId: string | null;
  createdAt: string;
  rowVersion: number;
}

export interface TemplateJobDuty {
  sortOrder: number;
  description: string;
}

export interface TemplateUnitDefinition {
  elementKey: string;
  parentElementKey: string | null;
  name: string;
  unitType: string;
  sortOrder: number;
  isRequired: boolean;
}

export interface TemplateJobDefinition {
  elementKey: string;
  title: string;
  level: string | null;
  summary: string | null;
  qualifications: string | null;
  duties: TemplateJobDuty[];
}

export interface TemplatePositionDefinition {
  elementKey: string;
  unitElementKey: string;
  jobElementKey: string;
  titleOverride: string | null;
  headcount: number;
  reportsToElementKey: string | null;
  isRequired: boolean;
}

export interface TemplateRoleAuthority {
  authorityCode: string;
  constraintJson: string | null;
}

export interface TemplateRoleDefinition {
  elementKey: string;
  name: string;
  scopeKind: string;
  description: string | null;
  authorities: TemplateRoleAuthority[];
}

export interface TemplateResponsibilityDefinition {
  elementKey: string;
  title: string;
  description: string | null;
  category: string;
}

export interface TemplateUnitResponsibilityLink {
  unitElementKey: string;
  responsibilityElementKey: string;
}

export interface TemplatePositionResponsibilityLink {
  positionElementKey: string;
  responsibilityElementKey: string;
}

export interface TemplateRoleResponsibilityLink {
  roleElementKey: string;
  responsibilityElementKey: string;
}

export interface TemplateWorkforceRequirement {
  requirementId: string;
  positionElementKey: string;
  holderKind: string;
  minCount: number;
  maxCount: number | null;
  capabilityOrQualification: string | null;
}

export interface TemplatePolicyAssociation {
  policyKey: string;
  unitElementKey: string | null;
  roleElementKey: string | null;
}

export interface TemplateWorkflowAssociation {
  workflowPackageKey: string;
  unitElementKey: string | null;
  positionElementKey: string | null;
  roleElementKey: string | null;
}

export interface TemplateScheduleExpectation {
  scheduleKind: string;
  cadence: string;
  description: string | null;
  reportingExpectation: string | null;
  unitElementKey: string | null;
  positionElementKey: string | null;
  roleElementKey: string | null;
}

export interface OrganizationTemplateContent {
  units: TemplateUnitDefinition[];
  jobs: TemplateJobDefinition[];
  positions: TemplatePositionDefinition[];
  roles: TemplateRoleDefinition[];
  responsibilities: TemplateResponsibilityDefinition[];
  unitResponsibilities: TemplateUnitResponsibilityLink[];
  positionResponsibilities: TemplatePositionResponsibilityLink[];
  roleResponsibilities: TemplateRoleResponsibilityLink[];
  workforceRequirements: TemplateWorkforceRequirement[];
  policyAssociations: TemplatePolicyAssociation[];
  workflowAssociations: TemplateWorkflowAssociation[];
  scheduleExpectations: TemplateScheduleExpectation[];
}

export const emptyOrganizationTemplateContent = (): OrganizationTemplateContent => ({
  units: [],
  jobs: [],
  positions: [],
  roles: [],
  responsibilities: [],
  unitResponsibilities: [],
  positionResponsibilities: [],
  roleResponsibilities: [],
  workforceRequirements: [],
  policyAssociations: [],
  workflowAssociations: [],
  scheduleExpectations: [],
});

export interface OrganizationTemplateAdoption {
  adoptionId: string;
  organizationId: string;
  templateVersionId: string;
  templateId: string;
  adoptedAt: string;
  adoptedByPrincipalId: string;
  status: string;
  rowVersion: number;
}

export interface TemplateUpdateProposal {
  proposalId: string;
  organizationId: string;
  adoptionId: string;
  fromVersionId: string;
  toVersionId: string;
  status: string;
  diffSummaryJson: string | null;
  createdByPrincipalId: string;
  approvedByPrincipalId: string | null;
  createdAt: string;
  decidedAt: string | null;
  rowVersion: number;
}

export interface OrganizationTemplateDiffEntry {
  kind: string;
  elementKey: string;
  change: string;
  field: string;
  before: string | null;
  after: string | null;
}

export interface OrganizationTemplateProposalPreview {
  proposal: TemplateUpdateProposal;
  diff: OrganizationTemplateDiffEntry[];
}

export interface OrganizationTemplateProposalApplyResult {
  proposal: TemplateUpdateProposal;
  instantiation: OrganizationTemplateInstantiationResult;
  appliedDiff: OrganizationTemplateDiffEntry[];
}

export interface OrganizationTemplateInstantiationRequest {
  templateVersionId: string;
  adoptionId?: string | null;
  mode?: string;
  effectiveFrom: string;
}

export interface TemplateInstantiationPlanItem {
  kind: string;
  elementKey: string;
  action: string;
  existingRecordId: string | null;
  message: string | null;
}

export interface TemplateInstantiationConflict {
  kind: string;
  elementKey: string;
  message: string;
}

export interface OrganizationTemplateInstantiationPreview {
  instantiationId: string;
  organizationId: string;
  templateVersionId: string;
  mode: string;
  planned: TemplateInstantiationPlanItem[];
  conflicts: TemplateInstantiationConflict[];
  canApply: boolean;
}

export interface OrganizationTemplateInstantiationResult {
  instantiation: {
    instantiationId: string;
    organizationId: string;
    adoptionId: string | null;
    templateVersionId: string;
    mode: string;
    startedAt: string;
    completedAt: string | null;
    status: string;
    summaryJson: string | null;
    actorPrincipalId: string;
  };
  created: { kind: string; elementKey: string; recordId: string }[];
  staffingNeeds: {
    requirementId: string;
    positionElementKey: string;
    holderKind: string;
    minCount: number;
    maxCount: number | null;
    capabilityOrQualification: string | null;
  }[];
}

export interface OrganizationTemplateExportDocument {
  formatVersion: string;
  templateId: string;
  ownerOrganizationId: string | null;
  key: string;
  name: string;
  description: string | null;
  visibility: string;
  versionNo: number;
  changelog: string | null;
  contentHash: string;
  content: OrganizationTemplateContent;
}

export interface OrganizationTemplateCreateRequest {
  key: string;
  name: string;
  description?: string | null;
  visibility?: string;
}

export const organizationTemplatesApi = {
  organizationTemplates: (organizationId: string) =>
    request<{ organizationId: string; templates: OrganizationTemplate[] }>(
      `${orgPath(organizationId)}/templates?includePlatform=true`,
    ),
  createOrganizationTemplate: (
    organizationId: string,
    body: OrganizationTemplateCreateRequest,
  ) =>
    request<OrganizationTemplate>(`${orgPath(organizationId)}/templates`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),
  deprecateOrganizationTemplate: (
    organizationId: string,
    templateId: string,
    expectedRowVersion: number,
  ) =>
    request<OrganizationTemplate>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}`,
      {
        method: 'PATCH',
        body: JSON.stringify({ status: 'deprecated', expectedRowVersion }),
      },
    ),
  organizationTemplateVersions: (organizationId: string, templateId: string) =>
    request<{ organizationId: string; templateId: string; versions: OrganizationTemplateVersion[] }>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/versions`,
    ),
  createOrganizationTemplateVersion: (
    organizationId: string,
    templateId: string,
    changelog?: string | null,
  ) =>
    request<OrganizationTemplateVersion>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/versions`,
      {
        method: 'POST',
        body: JSON.stringify({ changelog: changelog ?? null }),
      },
    ),
  organizationTemplateContent: (
    organizationId: string,
    templateId: string,
    templateVersionId: string,
  ) =>
    request<{
      organizationId: string;
      templateId: string;
      templateVersionId: string;
      content: OrganizationTemplateContent;
    }>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/versions/${encodeURIComponent(templateVersionId)}/content`,
    ),
  updateOrganizationTemplateContent: (
    organizationId: string,
    templateId: string,
    templateVersionId: string,
    content: OrganizationTemplateContent,
  ) =>
    request<OrganizationTemplateVersion>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/versions/${encodeURIComponent(templateVersionId)}/content`,
      {
        method: 'PUT',
        body: JSON.stringify(content),
      },
    ),
  publishOrganizationTemplateVersion: (
    organizationId: string,
    templateId: string,
    templateVersionId: string,
  ) =>
    request<OrganizationTemplateVersion>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/versions/${encodeURIComponent(templateVersionId)}/publish`,
      { method: 'POST' },
    ),
  createOrganizationTemplateDraft: (
    organizationId: string,
    templateId: string,
    sourceVersionId: string,
    changelog?: string | null,
  ) =>
    request<OrganizationTemplateVersion>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/versions/${encodeURIComponent(sourceVersionId)}/draft`,
      {
        method: 'POST',
        body: JSON.stringify({ changelog: changelog ?? null }),
      },
    ),
  exportOrganizationTemplateVersion: (
    organizationId: string,
    templateId: string,
    templateVersionId: string,
  ) =>
    request<OrganizationTemplateExportDocument>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/versions/${encodeURIComponent(templateVersionId)}/export`,
    ),
  previewOrganizationTemplateInstantiation: (
    organizationId: string,
    templateId: string,
    body: OrganizationTemplateInstantiationRequest,
  ) =>
    request<OrganizationTemplateInstantiationPreview>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/instantiate/preview`,
      { method: 'POST', body: JSON.stringify(body) },
    ),
  applyOrganizationTemplateInstantiation: (
    organizationId: string,
    templateId: string,
    body: OrganizationTemplateInstantiationRequest,
  ) =>
    request<OrganizationTemplateInstantiationResult>(
      `${orgPath(organizationId)}/templates/${encodeURIComponent(templateId)}/instantiate/apply`,
      { method: 'POST', body: JSON.stringify(body) },
    ),
  organizationTemplateAdoptions: (organizationId: string) =>
    request<{ organizationId: string; adoptions: OrganizationTemplateAdoption[] }>(
      `${orgPath(organizationId)}/template-adoptions`,
    ),
  adoptOrganizationTemplateVersion: (
    organizationId: string,
    templateVersionId: string,
  ) =>
    request<OrganizationTemplateAdoption>(
      `${orgPath(organizationId)}/template-adoptions`,
      {
        method: 'POST',
        body: JSON.stringify({ templateVersionId }),
      },
    ),
  withdrawOrganizationTemplateAdoption: (
    organizationId: string,
    adoptionId: string,
    expectedRowVersion: number,
  ) =>
    request<OrganizationTemplateAdoption>(
      `${orgPath(organizationId)}/template-adoptions/${encodeURIComponent(adoptionId)}/withdraw`,
      {
        method: 'POST',
        body: JSON.stringify({ expectedRowVersion }),
      },
    ),
  templateUpdateProposals: (organizationId: string) =>
    request<{ organizationId: string; proposals: TemplateUpdateProposal[] }>(
      `${orgPath(organizationId)}/template-update-proposals`,
    ),
  createTemplateUpdateProposal: (
    organizationId: string,
    adoptionId: string,
    toVersionId: string,
  ) =>
    request<TemplateUpdateProposal>(
      `${orgPath(organizationId)}/template-update-proposals`,
      {
        method: 'POST',
        body: JSON.stringify({ adoptionId, toVersionId }),
      },
    ),
  previewTemplateUpdateProposal: (organizationId: string, proposalId: string) =>
    request<OrganizationTemplateProposalPreview>(
      `${orgPath(organizationId)}/template-update-proposals/${encodeURIComponent(proposalId)}/preview`,
      { method: 'POST' },
    ),
  approveTemplateUpdateProposal: (
    organizationId: string,
    proposalId: string,
    expectedRowVersion: number,
  ) =>
    request<TemplateUpdateProposal>(
      `${orgPath(organizationId)}/template-update-proposals/${encodeURIComponent(proposalId)}/approve`,
      {
        method: 'POST',
        body: JSON.stringify({ expectedRowVersion }),
      },
    ),
  applyTemplateUpdateProposal: (
    organizationId: string,
    proposalId: string,
    expectedRowVersion: number,
  ) =>
    request<OrganizationTemplateProposalApplyResult>(
      `${orgPath(organizationId)}/template-update-proposals/${encodeURIComponent(proposalId)}/apply`,
      {
        method: 'POST',
        body: JSON.stringify({ expectedRowVersion }),
      },
    ),
};
