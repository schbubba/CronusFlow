import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type OrganizationTemplate,
  type OrganizationTemplateAdoption,
  type OrganizationTemplateDiffEntry,
  type OrganizationTemplateVersion,
  type TemplateUpdateProposal,
} from '../api/client';
import {
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/shared/Feedback';
import { PageHeader } from '../components/shared/PageHeader';
import { useOrganizationForPage, WorkforceSectionNav } from '../components/workforce/shared';
import { OrganizationTemplateEditorSections } from './OrganizationTemplateEditorSections';
import { OrganizationTemplateProposalSections } from './OrganizationTemplateProposalSections';
import { useOrganizationTemplateActions } from './useOrganizationTemplateActions';

export function OrganizationTemplatesPage() {
  const { organizationId = '' } = useParams<{ organizationId: string }>();
  const {
    selected: organization,
    loading: organizationLoading,
    loadError: organizationError,
    has,
  } = useOrganizationForPage(organizationId);
  const canRead = has('organization.template.read');
  const canManage = has('organization.template.manage');
  const alive = useRef(true);

  const [templates, setTemplates] = useState<OrganizationTemplate[]>([]);
  const [adoptions, setAdoptions] = useState<OrganizationTemplateAdoption[]>([]);
  const [proposals, setProposals] = useState<TemplateUpdateProposal[]>([]);
  const [versions, setVersions] = useState<OrganizationTemplateVersion[]>([]);
  const [contentText, setContentText] = useState('');
  const [selectedTemplateId, setSelectedTemplateId] = useState('');
  const [selectedVersionId, setSelectedVersionId] = useState('');
  const [loading, setLoading] = useState(false);
  const [versionsLoading, setVersionsLoading] = useState(false);
  const [contentLoading, setContentLoading] = useState(false);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [dependencyError, setDependencyError] = useState<ErrorState | null>(null);
  const [mutationError, setMutationError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [templateKey, setTemplateKey] = useState('');
  const [templateName, setTemplateName] = useState('');
  const [templateDescription, setTemplateDescription] = useState('');
  const [versionChangelog, setVersionChangelog] = useState('');
  const [adoptionId, setAdoptionId] = useState('');
  const [targetVersionId, setTargetVersionId] = useState('');
  const [proposalDiffs, setProposalDiffs] = useState<
    Record<string, OrganizationTemplateDiffEntry[]>
  >({});
  const [applyTarget, setApplyTarget] = useState<TemplateUpdateProposal | null>(
    null,
  );
  const [exportedHash, setExportedHash] = useState<string | null>(null);

  const selectedTemplate =
    templates.find((item) => item.templateId === selectedTemplateId) ?? null;
  const selectedVersion =
    versions.find((item) => item.templateVersionId === selectedVersionId) ?? null;
  const activeAdoptions = useMemo(
    () =>
      adoptions.filter(
        (item) =>
          item.status === 'active' && item.templateId === selectedTemplateId,
      ),
    [adoptions, selectedTemplateId],
  );
  const publishedVersions = versions.filter(
    (item) => item.status === 'published' || item.status === 'deprecated',
  );
  const selectedAdoption =
    activeAdoptions.find((item) => item.adoptionId === adoptionId) ?? null;
  const adoptedVersion = selectedAdoption
    ? versions.find(
        (item) => item.templateVersionId === selectedAdoption.templateVersionId,
      ) ?? null
    : null;
  const proposalTargetVersions = publishedVersions.filter(
    (item) =>
      !adoptedVersion || item.versionNo > adoptedVersion.versionNo,
  );
  const templateProposals = proposals.filter((item) => {
    const adoption = adoptions.find(
      (candidate) => candidate.adoptionId === item.adoptionId,
    );
    return !adoption || adoption.templateId === selectedTemplateId;
  });

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    setTemplates([]);
    setAdoptions([]);
    setProposals([]);
    setVersions([]);
    setSelectedTemplateId('');
    setSelectedVersionId('');
    setContentText('');
    setProposalDiffs({});
    setApplyTarget(null);
    setExportedHash(null);
    setMutationError(null);
    setNotice(null);
    setDependencyError(null);
  }, [organizationId]);

  const loadAll = useCallback(async () => {
    if (!canRead) {
      return;
    }
    setLoading(true);
    setLoadError(null);
    try {
      const [templateResult, adoptionResult, proposalResult] =
        await Promise.all([
          api.organizationTemplates(organizationId),
          api.organizationTemplateAdoptions(organizationId),
          api.templateUpdateProposals(organizationId),
        ]);
      if (!alive.current) {
        return;
      }
      setTemplates(templateResult.templates);
      setAdoptions(adoptionResult.adoptions);
      setProposals(proposalResult.proposals);
      setProposalDiffs((current) => {
        const next = { ...current };
        for (const proposal of proposalResult.proposals) {
          if (proposal.diffSummaryJson && !next[proposal.proposalId]) {
            try {
              const parsed = JSON.parse(proposal.diffSummaryJson) as {
                diff?: OrganizationTemplateDiffEntry[];
              };
              if (Array.isArray(parsed.diff)) {
                next[proposal.proposalId] = parsed.diff;
              }
            } catch {
              // Keep the proposal usable even if stored summary text is malformed.
            }
          }
        }
        return next;
      });
      setSelectedTemplateId((current) =>
        current &&
        templateResult.templates.some((item) => item.templateId === current)
          ? current
          : (templateResult.templates[0]?.templateId ?? ''),
      );
    } catch (cause) {
      if (alive.current) {
        setLoadError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setLoading(false);
      }
    }
  }, [canRead, organizationId]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const loadVersions = useCallback(
    async (templateId: string) => {
      if (!canRead || !templateId) {
        setVersions([]);
        setSelectedVersionId('');
        return;
      }
      setVersionsLoading(true);
      setDependencyError(null);
      try {
        const result = await api.organizationTemplateVersions(
          organizationId,
          templateId,
        );
        if (!alive.current) {
          return;
        }
        setVersions(result.versions);
        setSelectedVersionId((current) => {
          if (result.versions.some((item) => item.templateVersionId === current)) {
            return current;
          }
          const draft = result.versions.find((item) => item.status === 'draft');
          const latest =
            result.versions[result.versions.length - 1] ?? null;
          return draft?.templateVersionId ?? latest?.templateVersionId ?? '';
        });
      } catch (cause) {
        if (alive.current) {
          setDependencyError(errorState(cause));
        }
      } finally {
        if (alive.current) {
          setVersionsLoading(false);
        }
      }
    },
    [canRead, organizationId],
  );

  useEffect(() => {
    setExportedHash(null);
    void loadVersions(selectedTemplateId);
  }, [loadVersions, selectedTemplateId]);

  const loadContent = useCallback(
    async (templateId: string, templateVersionId: string) => {
      if (!canRead || !templateId || !templateVersionId) {
        setContentText('');
        return;
      }
      setContentLoading(true);
      setDependencyError(null);
      try {
        const result = await api.organizationTemplateContent(
          organizationId,
          templateId,
          templateVersionId,
        );
        if (!alive.current) {
          return;
        }
        setContentText(JSON.stringify(result.content, null, 2));
      } catch (cause) {
        if (alive.current) {
          setDependencyError(errorState(cause));
        }
      } finally {
        if (alive.current) {
          setContentLoading(false);
        }
      }
    },
    [canRead, organizationId],
  );

  useEffect(() => {
    void loadContent(selectedTemplateId, selectedVersionId);
  }, [loadContent, selectedTemplateId, selectedVersionId]);

  useEffect(() => {
    if (
      activeAdoptions.length > 0 &&
      !activeAdoptions.some((item) => item.adoptionId === adoptionId)
    ) {
      setAdoptionId(activeAdoptions[0].adoptionId);
    }
    if (activeAdoptions.length === 0 && adoptionId) {
      setAdoptionId('');
    }
  }, [activeAdoptions, adoptionId]);

  useEffect(() => {
    if (
      proposalTargetVersions.length > 0 &&
      !proposalTargetVersions.some(
        (item) => item.templateVersionId === targetVersionId,
      )
    ) {
      setTargetVersionId(proposalTargetVersions[0].templateVersionId);
    }
    if (proposalTargetVersions.length === 0 && targetVersionId) {
      setTargetVersionId('');
    }
  }, [proposalTargetVersions, targetVersionId]);

  const {
    createTemplate,
    createVersion,
    saveContent,
    publishVersion,
    adoptVersion,
    exportVersion,
    createProposal,
    previewProposal,
    approveProposal,
    confirmApply,
  } = useOrganizationTemplateActions({
    organizationId,
    alive,
    loadAll,
    loadVersions,
    selectedTemplate,
    selectedVersion,
    contentText,
    templateKey,
    templateName,
    templateDescription,
    versionChangelog,
    adoptionId,
    targetVersionId,
    applyTarget,
    setApplyTarget,
    setSelectedTemplateId,
    setSelectedVersionId,
    setVersions,
    setProposals,
    setProposalDiffs,
    setExportedHash,
    setTargetVersionId,
    setTemplateKey,
    setTemplateName,
    setTemplateDescription,
    setVersionChangelog,
    setMutationError,
    setNotice,
    setBusy,
  });

  const applyDiff = applyTarget
    ? proposalDiffs[applyTarget.proposalId] ?? []
    : [];

  return (
    <section className="page">
      <PageHeader
        title="Templates"
        description={
          organization
            ? `Reusable organization templates for ${organization.name}.`
            : 'Reusable organization templates.'
        }
        back={{ to: '/organizations', label: 'Back to organizations' }}
      />

      {organizationLoading && <LoadingState label="Loading templates…" />}
      {!organizationLoading && organizationError && (
        <ErrorNotice error={organizationError} />
      )}
      {!organizationLoading && !organizationError && organization && !canRead && (
        <PermissionDenied>
          Viewing templates needs organization.template.read in this
          organization.
        </PermissionDenied>
      )}

      {!organizationLoading && !organizationError && organization && canRead && (
        <>
          <WorkforceSectionNav
            organizationId={organizationId}
            current="templates"
          />

          {notice && (
            <p className="notice" role="status">
              {notice}
            </p>
          )}
          {mutationError && (
            <ErrorNotice error={mutationError} title="Could not save changes" />
          )}
          {dependencyError && (
            <ErrorNotice
              error={dependencyError}
              onRetry={() => {
                void loadVersions(selectedTemplateId);
                void loadContent(selectedTemplateId, selectedVersionId);
              }}
              retryLabel="Reload template"
            />
          )}
          {loadError && (
            <ErrorNotice
              error={loadError}
              onRetry={() => void loadAll()}
              retryLabel="Reload templates"
            />
          )}

          {loading ? (
            <LoadingState label="Loading templates…" />
          ) : (
            <>
              <OrganizationTemplateEditorSections
                templates={templates}
                selectedTemplateId={selectedTemplateId}
                setSelectedTemplateId={setSelectedTemplateId}
                selectedTemplate={selectedTemplate}
                canManage={canManage}
                busy={busy}
                templateKey={templateKey}
                setTemplateKey={setTemplateKey}
                templateName={templateName}
                setTemplateName={setTemplateName}
                templateDescription={templateDescription}
                setTemplateDescription={setTemplateDescription}
                createTemplate={(event) => void createTemplate(event)}
                versionsLoading={versionsLoading}
                versions={versions}
                selectedVersionId={selectedVersionId}
                setSelectedVersionId={setSelectedVersionId}
                versionChangelog={versionChangelog}
                setVersionChangelog={setVersionChangelog}
                createVersion={(event) => void createVersion(event)}
                selectedVersion={selectedVersion}
                saveContent={() => void saveContent()}
                publishVersion={() => void publishVersion()}
                adoptVersion={() => void adoptVersion()}
                exportVersion={() => void exportVersion()}
                exportedHash={exportedHash}
                contentLoading={contentLoading}
                contentText={contentText}
                setContentText={setContentText}
              />

              <OrganizationTemplateProposalSections
                templates={templates}
                adoptions={adoptions}
                activeAdoptions={activeAdoptions}
                adoptionId={adoptionId}
                setAdoptionId={setAdoptionId}
                proposalTargetVersions={proposalTargetVersions}
                targetVersionId={targetVersionId}
                setTargetVersionId={setTargetVersionId}
                createProposal={(event) => void createProposal(event)}
                canManage={canManage}
                busy={busy}
                templateProposals={templateProposals}
                proposalDiffs={proposalDiffs}
                previewProposal={(proposal) => void previewProposal(proposal)}
                approveProposal={(proposal) => void approveProposal(proposal)}
                setApplyTarget={setApplyTarget}
                applyTarget={applyTarget}
                applyDiff={applyDiff}
                confirmApply={() => void confirmApply()}
                onCancelApply={() => {
                  if (!busy) {
                    setApplyTarget(null);
                  }
                }}
              />
            </>
          )}
        </>
      )}
    </section>
  );
}

export default OrganizationTemplatesPage;
