import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { useParams } from 'react-router-dom';
import {
  api,
  type OrganizationTemplate,
  type OrganizationTemplateAdoption,
  type OrganizationTemplateContent,
  type OrganizationTemplateDiffEntry,
  type OrganizationTemplateVersion,
  type TemplateUpdateProposal,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from '../components/shared/Feedback';
import { ConfirmDialog } from '../components/shared/ConfirmDialog';
import { PageHeader } from '../components/shared/PageHeader';
import { useOrganizationForPage, WorkforceSectionNav } from '../components/workforce/shared';

function versionLabel(version: OrganizationTemplateVersion) {
  return `Version ${version.versionNo} · ${version.status}`;
}

function formatDiffEntry(entry: OrganizationTemplateDiffEntry) {
  const field = entry.field ? ` (${entry.field})` : '';
  const values =
    entry.before || entry.after
      ? `: ${entry.before ?? 'none'} → ${entry.after ?? 'none'}`
      : '';
  return `${entry.kind} ${entry.elementKey} · ${entry.change}${field}${values}`;
}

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
    if (
      proposalTargetVersions.length === 0 &&
      targetVersionId
    ) {
      setTargetVersionId('');
    }
  }, [proposalTargetVersions, targetVersionId]);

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
              <section className="card" aria-labelledby="templates-heading">
                <h2 id="templates-heading">Organization templates</h2>
                <p className="muted">
                  Templates are reusable definitions. Publishing a new version
                  does not change organization data until an update is
                  explicitly applied.
                </p>
                {templates.length === 0 ? (
                  <EmptyState>No templates are available yet.</EmptyState>
                ) : (
                  <label className="field">
                    <span>Template</span>
                    <select
                      value={selectedTemplateId}
                      onChange={(event) =>
                        setSelectedTemplateId(event.target.value)
                      }
                    >
                      {templates.map((template) => (
                        <option
                          key={template.templateId}
                          value={template.templateId}
                        >
                          {template.name} ({template.key}) · {template.visibility}
                        </option>
                      ))}
                    </select>
                  </label>
                )}

                {canManage && (
                  <form
                    className="form-grid"
                    aria-label="Create template"
                    onSubmit={(event) => void createTemplate(event)}
                  >
                    <label className="field">
                      <span>Template key</span>
                      <input
                        required
                        value={templateKey}
                        onChange={(event) => setTemplateKey(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Template name</span>
                      <input
                        required
                        value={templateName}
                        onChange={(event) => setTemplateName(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Template description</span>
                      <input
                        value={templateDescription}
                        onChange={(event) =>
                          setTemplateDescription(event.target.value)
                        }
                      />
                    </label>
                    <div className="actions">
                      <BusyButton type="submit" busy={busy}>
                        Create template
                      </BusyButton>
                    </div>
                  </form>
                )}
              </section>

              {selectedTemplate && (
                <section className="card" aria-labelledby="template-versions-heading">
                  <h2 id="template-versions-heading">
                    Versions of {selectedTemplate.name}
                  </h2>
                  {versionsLoading ? (
                    <LoadingState label="Loading versions…" />
                  ) : versions.length === 0 ? (
                    <EmptyState>No template versions exist yet.</EmptyState>
                  ) : (
                    <label className="field">
                      <span>Version</span>
                      <select
                        value={selectedVersionId}
                        onChange={(event) =>
                          setSelectedVersionId(event.target.value)
                        }
                      >
                        {versions.map((version) => (
                          <option
                            key={version.templateVersionId}
                            value={version.templateVersionId}
                          >
                            {versionLabel(version)}
                          </option>
                        ))}
                      </select>
                    </label>
                  )}

                  {canManage && (
                    <form
                      className="form-grid"
                      aria-label="Create template version"
                      onSubmit={(event) => void createVersion(event)}
                    >
                      <label className="field">
                        <span>Version changelog</span>
                        <input
                          value={versionChangelog}
                          onChange={(event) =>
                            setVersionChangelog(event.target.value)
                          }
                        />
                      </label>
                      <div className="actions">
                        <BusyButton type="submit" busy={busy}>
                          Create version
                        </BusyButton>
                      </div>
                    </form>
                  )}

                  {selectedVersion && (
                    <>
                      <div className="actions">
                        {canManage && selectedVersion.status === 'draft' && (
                          <>
                            <BusyButton busy={busy} onClick={() => void saveContent()}>
                              Save draft content
                            </BusyButton>
                            <BusyButton
                              busy={busy}
                              onClick={() => void publishVersion()}
                            >
                              Publish version
                            </BusyButton>
                          </>
                        )}
                        {canManage && selectedVersion.status !== 'draft' && (
                          <>
                            <BusyButton busy={busy} onClick={() => void adoptVersion()}>
                              Adopt version
                            </BusyButton>
                            <BusyButton busy={busy} onClick={() => void exportVersion()}>
                              Export version
                            </BusyButton>
                          </>
                        )}
                      </div>

                      {selectedVersion.contentHash && (
                        <p className="muted">
                          Published content hash: <code>{selectedVersion.contentHash}</code>
                        </p>
                      )}
                      {exportedHash && (
                        <p className="notice" role="note">
                          Export verified with content hash{' '}
                          <code>{exportedHash}</code>.
                        </p>
                      )}

                      {contentLoading ? (
                        <LoadingState label="Loading draft content…" />
                      ) : (
                        <label className="field">
                          <span>Draft content JSON</span>
                          <textarea
                            rows={14}
                            readOnly={!canManage || selectedVersion.status !== 'draft'}
                            value={contentText}
                            onChange={(event) => setContentText(event.target.value)}
                          />
                        </label>
                      )}
                    </>
                  )}
                </section>
              )}

              <section className="card" aria-labelledby="template-adoptions-heading">
                <h2 id="template-adoptions-heading">Adoptions</h2>
                {adoptions.length === 0 ? (
                  <EmptyState>No template versions are adopted yet.</EmptyState>
                ) : (
                  <ul className="list">
                    {adoptions.map((adoption) => (
                      <li key={adoption.adoptionId}>
                        {templates.find((item) => item.templateId === adoption.templateId)
                          ?.name ?? adoption.templateId}{' '}
                        · {adoption.templateVersionId} · {adoption.status}
                      </li>
                    ))}
                  </ul>
                )}

                {canManage && activeAdoptions.length > 0 && (
                  <form
                    className="form-grid"
                    aria-label="Create update proposal"
                    onSubmit={(event) => void createProposal(event)}
                  >
                    <label className="field">
                      <span>Adopted version</span>
                      <select
                        value={adoptionId}
                        onChange={(event) => setAdoptionId(event.target.value)}
                      >
                        {activeAdoptions.map((adoption) => (
                          <option
                            key={adoption.adoptionId}
                            value={adoption.adoptionId}
                          >
                            {adoption.adoptionId}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className="field">
                      <span>Target version</span>
                      <select
                        value={targetVersionId}
                        onChange={(event) => setTargetVersionId(event.target.value)}
                      >
                        {proposalTargetVersions.map((version) => (
                          <option
                            key={version.templateVersionId}
                            value={version.templateVersionId}
                          >
                            {versionLabel(version)}
                          </option>
                        ))}
                      </select>
                    </label>
                    <div className="actions">
                      <BusyButton
                        type="submit"
                        busy={busy}
                        disabled={!targetVersionId}
                      >
                        Create update proposal
                      </BusyButton>
                    </div>
                  </form>
                )}
              </section>

              <section className="card" aria-labelledby="template-proposals-heading">
                <h2 id="template-proposals-heading">Update proposals</h2>
                {templateProposals.length === 0 ? (
                  <EmptyState>No update proposals exist yet.</EmptyState>
                ) : (
                  <div className="table-wrap">
                    <table className="table">
                      <thead>
                        <tr>
                          <th scope="col">Proposal</th>
                          <th scope="col">Status</th>
                          <th scope="col">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {templateProposals.map((proposal) => {
                          const diff = proposalDiffs[proposal.proposalId];
                          return (
                            <tr key={proposal.proposalId}>
                              <th scope="row">
                                {proposal.proposalId}
                                <div className="muted">
                                  {proposal.fromVersionId} → {proposal.toVersionId}
                                </div>
                              </th>
                              <td>
                                <span className="badge">{proposal.status}</span>
                              </td>
                              <td>
                                {canManage && (
                                  <div className="actions">
                                    {(proposal.status === 'draft' ||
                                      proposal.status === 'previewed' ||
                                      proposal.status === 'stale') && (
                                      <BusyButton
                                        busy={busy}
                                        onClick={() => void previewProposal(proposal)}
                                      >
                                        Preview update
                                      </BusyButton>
                                    )}
                                    {proposal.status === 'previewed' && (
                                      <BusyButton
                                        busy={busy}
                                        onClick={() => void approveProposal(proposal)}
                                      >
                                        Approve update
                                      </BusyButton>
                                    )}
                                    {proposal.status === 'approved' && diff && (
                                      <BusyButton
                                        busy={busy}
                                        onClick={() => setApplyTarget(proposal)}
                                      >
                                        Apply update
                                      </BusyButton>
                                    )}
                                  </div>
                                )}
                              </td>
                            </tr>
                          );
                        })}
                      </tbody>
                    </table>
                  </div>
                )}

                {Object.entries(proposalDiffs).map(([proposalId, diff]) => (
                  <div key={proposalId}>
                    <h3>Update proposal diff</h3>
                    {diff.length === 0 ? (
                      <EmptyState>No differences were found.</EmptyState>
                    ) : (
                      <ul
                        className="list"
                        aria-label="Update proposal diff"
                      >
                        {diff.map((entry, index) => (
                          <li key={`${entry.kind}-${entry.elementKey}-${entry.field}-${index}`}>
                            {formatDiffEntry(entry)}
                          </li>
                        ))}
                      </ul>
                    )}
                  </div>
                ))}
              </section>
            </>
          )}

          {applyTarget && (
            <ConfirmDialog
              open
              title="Apply update proposal?"
              confirmLabel="Apply update"
              danger
              busy={busy}
              onCancel={() => {
                if (!busy) {
                  setApplyTarget(null);
                }
              }}
              onConfirm={() => void confirmApply()}
            >
              <p>
                These changes will be applied to the organization through the
                normal domain services.
              </p>
              {applyDiff.length === 0 ? (
                <p className="muted">No differences are recorded.</p>
              ) : (
                <ul className="list" aria-label="Confirmed update proposal diff">
                  {applyDiff.map((entry, index) => (
                    <li key={`${entry.kind}-${entry.elementKey}-${entry.field}-${index}`}>
                      {formatDiffEntry(entry)}
                    </li>
                  ))}
                </ul>
              )}
            </ConfirmDialog>
          )}
        </>
      )}
    </section>
  );
}

export default OrganizationTemplatesPage;
