import type {
  OrganizationTemplateDiffEntry,
  OrganizationTemplateVersion,
} from '../api/client';

export function versionLabel(version: OrganizationTemplateVersion) {
  return `Version ${version.versionNo} · ${version.status}`;
}

export function formatDiffEntry(entry: OrganizationTemplateDiffEntry) {
  const field = entry.field ? ` (${entry.field})` : '';
  const values =
    entry.before || entry.after
      ? `: ${entry.before ?? 'none'} → ${entry.after ?? 'none'}`
      : '';
  return `${entry.kind} ${entry.elementKey} · ${entry.change}${field}${values}`;
}
