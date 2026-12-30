import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type Organization } from '../../api/client';
import { errorState, type ErrorState } from '../../components/shared/Feedback';

export function useOrganizationForPage(organizationId: string) {
  const [organizations, setOrganizations] = useState<Organization[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setLoadError(null);
    api
      .organizations()
      .then((list) => {
        if (!active) {
          return;
        }
        setOrganizations(list);
        if (!list.some((item) => item.organizationId === organizationId)) {
          setLoadError({
            message: `Organization '${organizationId}' was not found or is not visible to your session.`,
            requestId: null,
          });
        }
      })
      .catch((cause) => {
        if (active) {
          setOrganizations([]);
          setLoadError(errorState(cause));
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
  }, [organizationId]);

  const selected =
    organizations.find((item) => item.organizationId === organizationId) ?? null;
  const permissions = selected?.permissions;
  const has = useCallback(
    (permission: string) => permissions?.includes(permission) ?? false,
    [permissions],
  );

  return { selected, loading, loadError, has };
}

export function WorkforceSectionNav({
  organizationId,
  current,
}: {
  organizationId: string;
  current: 'workforce' | 'agents' | 'positions' | 'governance' | 'templates';
}) {
  const base = `/organizations/${encodeURIComponent(organizationId)}`;
  const links = [
    { key: 'workforce', label: 'Workforce', to: `${base}/workforce` },
    { key: 'agents', label: 'AI workforce', to: `${base}/workforce/agents` },
    { key: 'positions', label: 'Positions', to: `${base}/workforce/positions` },
    { key: 'governance', label: 'Governance', to: `${base}/governance` },
    { key: 'templates', label: 'Templates', to: `${base}/templates` },
  ] as const;
  return (
    <nav className="actions" aria-label="Workforce and governance sections">
      {links.map((link) => (
        <Link
          key={link.key}
          className={link.key === current ? 'button primary' : 'button'}
          to={link.to}
          aria-current={link.key === current ? 'page' : undefined}
        >
          {link.label}
        </Link>
      ))}
    </nav>
  );
}

export const engagementTypeOptions = [
  'employee',
  'contractor',
  'intern',
  'volunteer',
  'consultant',
  'other',
] as const;

export const contactKindOptions = [
  'work_email',
  'work_phone',
  'mobile',
  'address',
  'other',
] as const;

export const humanLabel = (value: string) =>
  value
    .split('_')
    .map((part) => part.charAt(0).toUpperCase() + part.slice(1))
    .join(' ');

export const memberName = (member: {
  displayName: string | null;
  givenName: string;
  familyName: string | null;
}) =>
  member.displayName ||
  [member.givenName, member.familyName].filter(Boolean).join(' ') ||
  'Unnamed member';

export const todayDate = () => new Date().toISOString().slice(0, 10);
