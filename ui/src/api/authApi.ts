import { request } from './http';
import { setSessionScopes } from './session';
import type {
  ApiToken,
  CreatedToken,
  Device,
  HostedAuthConfig,
  HostedSupportConsent,
  Me,
  PairingGrant,
  TokenCreateRequest,
} from './types';

export const authApi = {
  me: async () => {
    const identity = await request<Me>('/api/auth/me');
    setSessionScopes(identity.scopes);
    return identity;
  },

  setup: (token: string, name: string, password: string) =>
    request<unknown>('/api/auth/setup', {
      method: 'POST',
      body: JSON.stringify({ token, name, password }),
    }),

  login: (name: string, password: string) =>
    request<Me>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ name, password }),
    }),

  logout: async () => {
    await request<void>('/api/auth/logout', { method: 'POST' });
    setSessionScopes(null);
  },

  changePassword: (currentPassword: string, newPassword: string) =>
    request<void>('/api/auth/password', {
      method: 'POST',
      body: JSON.stringify({ currentPassword, newPassword }),
    }),

  devices: () => request<Device[]>('/api/auth/devices'),

  revokeDevice: (id: string) =>
    request<void>(`/api/auth/devices/${encodeURIComponent(id)}`, { method: 'DELETE' }),

  tokens: () => request<ApiToken[]>('/api/auth/tokens'),

  createToken: (token: TokenCreateRequest) =>
    request<CreatedToken>('/api/auth/tokens', {
      method: 'POST',
      body: JSON.stringify(token),
    }),

  revokeToken: (id: string) =>
    request<void>(`/api/auth/tokens/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    }),

  pairingCode: (scopes: string[]) =>
    request<PairingGrant>('/api/auth/pairing-codes', {
      method: 'POST',
      body: JSON.stringify({ scopes, deviceName: 'tablet' }),
    }),

  hostedConfig: () => request<HostedAuthConfig>('/api/auth/hosted/config'),

  hostedMe: (plane: 'customer' | 'operator') => {
    const path =
      plane === 'operator'
        ? '/api/auth/me?plane=operator'
        : '/api/auth/me?plane=customer';
    return request<Me>(path);
  },

  hostedLogout: async (plane: 'customer' | 'operator') => {
    await request<void>(`/api/auth/hosted/${plane}/logout`, { method: 'POST' });
    setSessionScopes(null);
  },

  hostedSupportConsent: (grantId: string) =>
    request<HostedSupportConsent>(
      `/api/auth/hosted/support-consent/${encodeURIComponent(grantId)}`,
    ),

  decideHostedSupportConsent: (grantId: string, approve: boolean) =>
    request<HostedSupportConsent>(
      `/api/auth/hosted/support-consent/${encodeURIComponent(grantId)}/decision`,
      {
        method: 'POST',
        body: JSON.stringify({ approve }),
      },
    ),
};
