export const orgPath = (organizationId: string) =>
  `/api/organizations/${encodeURIComponent(organizationId)}`;

export const query = (params: Record<string, string | boolean | undefined | null>) => {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') {
      search.set(key, String(value));
    }
  }
  const text = search.toString();
  return text ? `?${text}` : '';
};

export interface FailureFree {
  organizationId: string;
}
