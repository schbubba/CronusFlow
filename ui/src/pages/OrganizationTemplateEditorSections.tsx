import type { FormEvent } from 'react';
import type {
  OrganizationTemplate,
  OrganizationTemplateVersion,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  LoadingState,
} from '../components/shared/Feedback';
import { versionLabel } from './organizationTemplateFormat';

interface OrganizationTemplateEditorSectionsProps {
  templates: OrganizationTemplate[];
  selectedTemplateId: string;
  setSelectedTemplateId: (value: string) => void;
  selectedTemplate: OrganizationTemplate | null;
  canManage: boolean;
  busy: boolean;
  templateKey: string;
  setTemplateKey: (value: string) => void;
  templateName: string;
  setTemplateName: (value: string) => void;
  templateDescription: string;
  setTemplateDescription: (value: string) => void;
  createTemplate: (event: FormEvent) => void;
  versionsLoading: boolean;
  versions: OrganizationTemplateVersion[];
  selectedVersionId: string;
  setSelectedVersionId: (value: string) => void;
  versionChangelog: string;
  setVersionChangelog: (value: string) => void;
  createVersion: (event: FormEvent) => void;
  selectedVersion: OrganizationTemplateVersion | null;
  saveContent: () => void;
  publishVersion: () => void;
  adoptVersion: () => void;
  exportVersion: () => void;
  exportedHash: string | null;
  contentLoading: boolean;
  contentText: string;
  setContentText: (value: string) => void;
}

export function OrganizationTemplateEditorSections({
  templates,
  selectedTemplateId,
  setSelectedTemplateId,
  selectedTemplate,
  canManage,
  busy,
  templateKey,
  setTemplateKey,
  templateName,
  setTemplateName,
  templateDescription,
  setTemplateDescription,
  createTemplate,
  versionsLoading,
  versions,
  selectedVersionId,
  setSelectedVersionId,
  versionChangelog,
  setVersionChangelog,
  createVersion,
  selectedVersion,
  saveContent,
  publishVersion,
  adoptVersion,
  exportVersion,
  exportedHash,
  contentLoading,
  contentText,
  setContentText,
}: OrganizationTemplateEditorSectionsProps) {
  return (
    <>
      <section className="card" aria-labelledby="templates-heading">
        <h2 id="templates-heading">Organization templates</h2>
        <p className="muted">
          Templates are reusable definitions. Publishing a new version does not
          change organization data until an update is explicitly applied.
        </p>
        {templates.length === 0 ? (
          <EmptyState>No templates are available yet.</EmptyState>
        ) : (
          <label className="field">
            <span>Template</span>
            <select
              value={selectedTemplateId}
              onChange={(event) => setSelectedTemplateId(event.target.value)}
            >
              {templates.map((template) => (
                <option key={template.templateId} value={template.templateId}>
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
            onSubmit={(event) => createTemplate(event)}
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
                onChange={(event) => setSelectedVersionId(event.target.value)}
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
              onSubmit={(event) => createVersion(event)}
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
                    <BusyButton busy={busy} onClick={() => saveContent()}>
                      Save draft content
                    </BusyButton>
                    <BusyButton busy={busy} onClick={() => publishVersion()}>
                      Publish version
                    </BusyButton>
                  </>
                )}
                {canManage && selectedVersion.status !== 'draft' && (
                  <>
                    <BusyButton busy={busy} onClick={() => adoptVersion()}>
                      Adopt version
                    </BusyButton>
                    <BusyButton busy={busy} onClick={() => exportVersion()}>
                      Export version
                    </BusyButton>
                  </>
                )}
              </div>

              {selectedVersion.contentHash && (
                <p className="muted">
                  Published content hash:{' '}
                  <code>{selectedVersion.contentHash}</code>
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
    </>
  );
}
