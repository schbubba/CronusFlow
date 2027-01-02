import type { FormEvent } from 'react';
import type {
  OrganizationTemplate,
  OrganizationTemplateAdoption,
  OrganizationTemplateDiffEntry,
  OrganizationTemplateVersion,
  TemplateUpdateProposal,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
} from '../components/shared/Feedback';
import { ConfirmDialog } from '../components/shared/ConfirmDialog';
import { formatDiffEntry, versionLabel } from './organizationTemplateFormat';

interface OrganizationTemplateProposalSectionsProps {
  templates: OrganizationTemplate[];
  adoptions: OrganizationTemplateAdoption[];
  activeAdoptions: OrganizationTemplateAdoption[];
  adoptionId: string;
  setAdoptionId: (value: string) => void;
  proposalTargetVersions: OrganizationTemplateVersion[];
  targetVersionId: string;
  setTargetVersionId: (value: string) => void;
  createProposal: (event: FormEvent) => void;
  canManage: boolean;
  busy: boolean;
  templateProposals: TemplateUpdateProposal[];
  proposalDiffs: Record<string, OrganizationTemplateDiffEntry[]>;
  previewProposal: (proposal: TemplateUpdateProposal) => void;
  approveProposal: (proposal: TemplateUpdateProposal) => void;
  setApplyTarget: (value: TemplateUpdateProposal) => void;
  applyTarget: TemplateUpdateProposal | null;
  applyDiff: OrganizationTemplateDiffEntry[];
  confirmApply: () => void;
  onCancelApply: () => void;
}

export function OrganizationTemplateProposalSections({
  templates,
  adoptions,
  activeAdoptions,
  adoptionId,
  setAdoptionId,
  proposalTargetVersions,
  targetVersionId,
  setTargetVersionId,
  createProposal,
  canManage,
  busy,
  templateProposals,
  proposalDiffs,
  previewProposal,
  approveProposal,
  setApplyTarget,
  applyTarget,
  applyDiff,
  confirmApply,
  onCancelApply,
}: OrganizationTemplateProposalSectionsProps) {
  return (
    <>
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
            onSubmit={(event) => createProposal(event)}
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
                                onClick={() => previewProposal(proposal)}
                              >
                                Preview update
                              </BusyButton>
                            )}
                            {proposal.status === 'previewed' && (
                              <BusyButton
                                busy={busy}
                                onClick={() => approveProposal(proposal)}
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
              <ul className="list" aria-label="Update proposal diff">
                {diff.map((entry, index) => (
                  <li
                    key={`${entry.kind}-${entry.elementKey}-${entry.field}-${index}`}
                  >
                    {formatDiffEntry(entry)}
                  </li>
                ))}
              </ul>
            )}
          </div>
        ))}
      </section>

      {applyTarget && (
        <ConfirmDialog
          open
          title="Apply update proposal?"
          confirmLabel="Apply update"
          danger
          busy={busy}
          onCancel={onCancelApply}
          onConfirm={() => confirmApply()}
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
                <li
                  key={`${entry.kind}-${entry.elementKey}-${entry.field}-${index}`}
                >
                  {formatDiffEntry(entry)}
                </li>
              ))}
            </ul>
          )}
        </ConfirmDialog>
      )}
    </>
  );
}
