import type { Dispatch, FormEvent, SetStateAction } from 'react';
import {
  api,
  type OrganizationTemplate,
  type OrganizationTemplateContent,
  type OrganizationTemplateDiffEntry,
  type OrganizationTemplateVersion,
  type TemplateUpdateProposal,
} from '../api/client';
import { errorState, messageError, type ErrorState } from '../components/shared/Feedback';

interface OrganizationTemplateActionOptions {
  organizationId: string;
  alive: { current: boolean };
  loadAll: () => Promise<void>;
  loadVersions: (templateId: string) => Promise<void>;
  selectedTemplate: OrganizationTemplate | null;
  selectedVersion: OrganizationTemplateVersion | null;
  contentText: string;
  templateKey: string;
  templateName: string;
  templateDescription: string;
  versionChangelog: string;
  adoptionId: string;
  targetVersionId: string;
  applyTarget: TemplateUpdateProposal | null;
  setApplyTarget: (value: TemplateUpdateProposal | null) => void;
  setSelectedTemplateId: (value: string) => void;
  setSelectedVersionId: (value: string) => void;
  setVersions: Dispatch<SetStateAction<OrganizationTemplateVersion[]>>;
  setProposals: Dispatch<SetStateAction<TemplateUpdateProposal[]>>;
  setProposalDiffs: Dispatch<
    SetStateAction<Record<string, OrganizationTemplateDiffEntry[]>>
  >;
  setExportedHash: (value: string | null) => void;
  setTargetVersionId: (value: string) => void;
  setTemplateKey: (value: string) => void;
  setTemplateName: (value: string) => void;
  setTemplateDescription: (value: string) => void;
  setVersionChangelog: (value: string) => void;
  setMutationError: (value: ErrorState | null) => void;
  setNotice: (value: string | null) => void;
  setBusy: (value: boolean) => void;
}

export function useOrganizationTemplateActions({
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
}: OrganizationTemplateActionOptions) {
  const runAction = async (
    action: () => Promise<void>,
    successNotice: string,
  ): Promise<boolean> => {
    setBusy(true);
    setMutationError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        setNotice(successNotice);
      }
      return true;
    } catch (cause) {
      if (alive.current) {
        setMutationError(errorState(cause));
      }
      return false;
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  const createTemplate = async (event: FormEvent) => {
    event.preventDefault();
    await runAction(async () => {
      const created = await api.createOrganizationTemplate(organizationId, {
        key: templateKey.trim(),
        name: templateName.trim(),
        description: templateDescription.trim() || null,
        visibility: 'private',
      });
      setTemplateKey('');
      setTemplateName('');
      setTemplateDescription('');
      await loadAll();
      if (alive.current) {
        setSelectedTemplateId(created.templateId);
      }
    }, 'Template created.');
  };

  const createVersion = async (event: FormEvent) => {
    event.preventDefault();
    if (!selectedTemplate) {
      return;
    }
    await runAction(async () => {
      const created = await api.createOrganizationTemplateVersion(
        organizationId,
        selectedTemplate.templateId,
        versionChangelog.trim() || null,
      );
      setVersionChangelog('');
      await loadVersions(selectedTemplate.templateId);
      if (alive.current) {
        setSelectedVersionId(created.templateVersionId);
      }
    }, 'Template draft version created.');
  };

  const saveContent = async () => {
    if (!selectedTemplate || !selectedVersion) {
      return;
    }
    let parsed: OrganizationTemplateContent;
    try {
      parsed = JSON.parse(contentText) as OrganizationTemplateContent;
    } catch {
      setMutationError(
        messageError('Draft content must be valid JSON before it can be saved.'),
      );
      return;
    }
    await runAction(async () => {
      const updated = await api.updateOrganizationTemplateContent(
        organizationId,
        selectedTemplate.templateId,
        selectedVersion.templateVersionId,
        parsed,
      );
      setVersions((current) =>
        current.map((item) =>
          item.templateVersionId === updated.templateVersionId
            ? updated
            : item,
        ),
      );
    }, 'Draft content saved.');
  };

  const publishVersion = async () => {
    if (!selectedTemplate || !selectedVersion) {
      return;
    }
    await runAction(async () => {
      const published = await api.publishOrganizationTemplateVersion(
        organizationId,
        selectedTemplate.templateId,
        selectedVersion.templateVersionId,
      );
      setVersions((current) =>
        current.map((item) =>
          item.templateVersionId === published.templateVersionId
            ? published
            : item,
        ),
      );
      await loadAll();
    }, 'Template version published.');
  };

  const adoptVersion = async () => {
    if (!selectedTemplate || !selectedVersion) {
      return;
    }
    await runAction(async () => {
      await api.adoptOrganizationTemplateVersion(
        organizationId,
        selectedVersion.templateVersionId,
      );
      await loadAll();
    }, 'Template version adopted.');
  };

  const exportVersion = async () => {
    if (!selectedTemplate || !selectedVersion) {
      return;
    }
    await runAction(async () => {
      const document = await api.exportOrganizationTemplateVersion(
        organizationId,
        selectedTemplate.templateId,
        selectedVersion.templateVersionId,
      );
      if (alive.current) {
        setExportedHash(document.contentHash);
      }
    }, 'Template version export verified.');
  };

  const createProposal = async (event: FormEvent) => {
    event.preventDefault();
    if (!adoptionId || !targetVersionId) {
      return;
    }
    await runAction(async () => {
      const created = await api.createTemplateUpdateProposal(
        organizationId,
        adoptionId,
        targetVersionId,
      );
      await loadAll();
      if (alive.current) {
        setProposalDiffs((current) => {
          const next = { ...current };
          delete next[created.proposalId];
          return next;
        });
      }
    }, 'Template update proposal created.');
  };

  const previewProposal = async (proposal: TemplateUpdateProposal) => {
    await runAction(async () => {
      const preview = await api.previewTemplateUpdateProposal(
        organizationId,
        proposal.proposalId,
      );
      setProposals((current) =>
        current.map((item) =>
          item.proposalId === preview.proposal.proposalId
            ? preview.proposal
            : item,
        ),
      );
      setProposalDiffs((current) => ({
        ...current,
        [proposal.proposalId]: preview.diff,
      }));
    }, 'Update proposal previewed.');
  };

  const approveProposal = async (proposal: TemplateUpdateProposal) => {
    await runAction(async () => {
      const approved = await api.approveTemplateUpdateProposal(
        organizationId,
        proposal.proposalId,
        proposal.rowVersion,
      );
      setProposals((current) =>
        current.map((item) =>
          item.proposalId === approved.proposalId ? approved : item,
        ),
      );
    }, 'Update proposal approved.');
  };

  const confirmApply = async () => {
    const target = applyTarget;
    if (!target) {
      return;
    }
    const applied = await runAction(async () => {
      await api.applyTemplateUpdateProposal(
        organizationId,
        target.proposalId,
        target.rowVersion,
      );
      await loadAll();
      setProposalDiffs((current) => {
        const next = { ...current };
        delete next[target.proposalId];
        return next;
      });
      setTargetVersionId('');
    }, 'Update proposal applied.');
    if (applied && alive.current) {
      setApplyTarget(null);
    }
  };

  return {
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
  };
}
