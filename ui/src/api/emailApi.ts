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

export type EmailDraftAttachment = {
  projectId: string;
  artifactId: string;
  version: number;
  fileName: string;
  mediaType: string;
  byteLength: number;
  sha256?: string | null;
};

export type EmailDraftVersion = {
  draftVersion: number;
  connectionId: string;
  senderIdentity: string;
  runId?: string | null;
  stepId?: string | null;
  operationId?: string | null;
  workItemId?: string | null;
  subject: string;
  bodyText: string;
  contentHash: string;
  to: string[];
  cc: string[];
  bcc: string[];
  attachments: EmailDraftAttachment[];
  createdByUserId: string;
  createdAt: string;
};

export type EmailDraftApproval = {
  approvalId: string;
  draftVersion: number;
  contentHash: string;
  decision: string;
  actorUserId: string;
  note?: string | null;
  decidedAt: string;
  expiresAt: string;
};

export type EmailSend = {
  sendId: string;
  draftId: string;
  draftVersion: number;
  contentHash: string;
  connectionId: string;
  approvalId: string;
  approverUserId: string;
  status: string;
  handoffPhase: string;
  attempts: number;
  maxAttempts: number;
  lastErrorCode?: string | null;
  lastError?: string | null;
  providerMessageId?: string | null;
  rfcMessageId?: string | null;
  acceptedAt?: string | null;
  createdAt: string;
  updatedAt: string;
};

export type EmailDraft = {
  draftId: string;
  projectId: string;
  connectionId: string;
  status: string;
  currentVersion: number;
  currentContentHash: string;
  version: number;
  createdByUserId: string;
  expiresAt: string;
  current?: EmailDraftVersion | null;
  approvals: EmailDraftApproval[];
  send?: EmailSend | null;
};

export type EmailDraftList = { items: EmailDraft[] };
export type EmailSendList = { items: EmailSend[] };
export type EmailSendException = {
  exceptionId: string;
  sendId: string;
  status: string;
  reasonCode: string;
  detail?: string | null;
  retryable: boolean;
  resolutionNote?: string | null;
  createdAt: string;
};
export type EmailSendExceptionList = { items: EmailSendException[] };

export type EmailDraftCreate = {
  projectId: string;
  connectionId: string;
  to: string[];
  cc?: string[];
  bcc?: string[];
  subject: string;
  bodyText: string;
  attachments?: EmailDraftAttachment[];
  runId?: string;
  stepId?: string;
  operationId?: string;
  workItemId?: string;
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

  verifyConnection: (connectionId: string, etag: string | null) =>
    requestDetailed<{
      success: boolean;
      errorCode?: string | null;
      safeError?: string | null;
      accountLabel?: string | null;
      capabilities: string[];
    }>(
      `/api/email/connections/${encodeURIComponent(connectionId)}/verify`,
      idempotencyInit('POST', undefined, etag),
    ),

  drafts: (projectId?: string) =>
    request<EmailDraftList>(
      `/api/email/drafts${projectId ? `?projectId=${encodeURIComponent(projectId)}` : ''}`,
    ),

  createDraft: (body: EmailDraftCreate) =>
    requestDetailed<EmailDraft>('/api/email/drafts', idempotencyInit('POST', body)),

  draft: (draftId: string) =>
    requestDetailed<EmailDraft>(
      `/api/email/drafts/${encodeURIComponent(draftId)}`,
    ),

  submitDraft: (draftId: string, etag: string | null) =>
    requestDetailed<EmailDraft>(
      `/api/email/drafts/${encodeURIComponent(draftId)}/submit`,
      idempotencyInit('POST', undefined, etag),
    ),

  approveDraft: (draftId: string, etag: string | null, note?: string) =>
    requestDetailed<EmailDraft>(
      `/api/email/drafts/${encodeURIComponent(draftId)}/approve`,
      idempotencyInit('POST', note ? { note } : {}, etag),
    ),

  rejectDraft: (draftId: string, etag: string | null, note?: string) =>
    requestDetailed<EmailDraft>(
      `/api/email/drafts/${encodeURIComponent(draftId)}/reject`,
      idempotencyInit('POST', note ? { note } : {}, etag),
    ),

  cancelDraft: (draftId: string, etag: string | null) =>
    requestDetailed<EmailDraft>(
      `/api/email/drafts/${encodeURIComponent(draftId)}/cancel`,
      idempotencyInit('POST', undefined, etag),
    ),

  sends: (status?: string) =>
    request<EmailSendList>(
      `/api/email/sends${status ? `?status=${encodeURIComponent(status)}` : ''}`,
    ),

  retrySend: (sendId: string) =>
    requestDetailed<EmailSend>(
      `/api/email/sends/${encodeURIComponent(sendId)}/retry`,
      idempotencyInit('POST'),
    ),

  sendExceptions: () => request<EmailSendExceptionList>('/api/email/send-exceptions'),

  resolveSendException: (exceptionId: string, note: string) =>
    requestDetailed<EmailSendException>(
      `/api/email/send-exceptions/${encodeURIComponent(exceptionId)}/resolve`,
      idempotencyInit('POST', { note }),
    ),
};
