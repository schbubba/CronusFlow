import { request, requestDetailed, ifMatch } from './http';

export type EmailSecretStatus = {
  secretSet: boolean;
  restartRequired: boolean;
  warning?: string | null;
};

export type EmailConnection = {
  connectionId: string;
  name: string;
  providerKind: string;
  status: string;
  config: Record<string, unknown>;
  grantedScopes: string[];
  capabilities: string[];
  accountLabel?: string | null;
  secretSet: boolean;
  vaultAvailable: boolean;
  lastErrorCode?: string | null;
  version: number;
  verifiedAt?: string | null;
  lastVerifiedAt?: string | null;
  createdAt: string;
  updatedAt: string;
  revokedAt?: string | null;
};

export type EmailConnectionList = { items: EmailConnection[] };

export type EmailGrant = {
  grantId: string;
  connectionId: string;
  projectId: string;
  operations: string[];
  status: string;
  version: number;
  createdAt: string;
  updatedAt: string;
  revokedAt?: string | null;
};

export type EmailConnectionDetail = {
  connection: EmailConnection;
  grants: EmailGrant[];
};

export type EmailOverview = {
  connectionCount: number;
  activeConnectionCount: number;
  pendingConnectionCount: number;
  disabledConnectionCount: number;
  revokedConnectionCount: number;
  providers: Record<string, boolean>;
  canRead: boolean;
  canManage: boolean;
  generatedAt: string;
};

export type EmailConnectionCreate = {
  name: string;
  providerKind: string;
  config: Record<string, unknown>;
};

function idempotencyInit(
  method: string,
  body?: unknown,
  etag?: string | null,
  key?: string,
): RequestInit {
  return {
    method,
    headers: {
      ...(etag ? ifMatch(etag) : {}),
      'Idempotency-Key': key ?? crypto.randomUUID(),
    },
    ...(body === undefined ? {} : { body: JSON.stringify(body) }),
  };
}

export const emailApi = {
  overview: () => request<EmailOverview>('/api/email/overview'),

  connections: () =>
    request<EmailConnectionList>('/api/email/connections'),

  connection: (connectionId: string) =>
    requestDetailed<EmailConnectionDetail>(
      `/api/email/connections/${encodeURIComponent(connectionId)}`,
    ),

  createConnection: (body: EmailConnectionCreate) =>
    request<EmailConnection>(
      '/api/email/connections',
      idempotencyInit('POST', body),
    ),

  updateConnection: (
    connectionId: string,
    body: { name?: string; status?: string; config?: Record<string, unknown> },
    etag: string | null,
  ) =>
    request<EmailConnection>(
      `/api/email/connections/${encodeURIComponent(connectionId)}`,
      idempotencyInit('PATCH', body, etag),
    ),

  revokeConnection: (connectionId: string, etag: string | null) =>
    request<EmailConnection>(
      `/api/email/connections/${encodeURIComponent(connectionId)}`,
      idempotencyInit('DELETE', undefined, etag),
    ),

  secretStatus: (connectionId: string) =>
    request<EmailSecretStatus>(
      `/api/email/connections/${encodeURIComponent(connectionId)}/secret`,
    ),

  setSecret: (connectionId: string, secret: string, etag: string | null) =>
    request<EmailSecretStatus>(
      `/api/email/connections/${encodeURIComponent(connectionId)}/secret`,
      idempotencyInit('PUT', { secret }, etag),
    ),

  removeSecret: (connectionId: string, etag: string | null) =>
    request<EmailSecretStatus>(
      `/api/email/connections/${encodeURIComponent(connectionId)}/secret`,
      idempotencyInit('DELETE', undefined, etag),
    ),
};
