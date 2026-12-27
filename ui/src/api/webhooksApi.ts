import type { components } from './generated/schema';
import { ifMatch, request, requestDetailed } from './http';

type Schemas = components['schemas'];

export type WebhookOverview = Schemas['WebhookOverview'];
export type WebhookEventCatalogue = Schemas['WebhookEventCatalogue'];
export type WebhookEventCatalogueEntry = Schemas['WebhookEventCatalogueEntry'];
export type WebhookSubscription = Schemas['WebhookSubscription'];
export type WebhookSubscriptionList = Schemas['WebhookSubscriptionList'];
export type WebhookSubscriptionWriteRequest =
  Schemas['WebhookSubscriptionWriteRequest'];
export type WebhookSubscriptionUpdateRequest =
  Schemas['WebhookSubscriptionUpdateRequest'];
export type WebhookInboundEndpoint = Schemas['WebhookInboundEndpoint'];
export type WebhookInboundEndpointList = Schemas['WebhookInboundEndpointList'];
export type WebhookInboundEndpointWriteRequest =
  Schemas['WebhookInboundEndpointWriteRequest'];
export type WebhookInboundEndpointUpdateRequest =
  Schemas['WebhookInboundEndpointUpdateRequest'];
export type WebhookSecretStatus = Schemas['WebhookSecretStatus'];
export type WebhookDelivery = Schemas['WebhookDelivery'];
export type WebhookDeliveryList = Schemas['WebhookDeliveryList'];
export type WebhookDeliveryDetail = Schemas['WebhookDeliveryDetail'];
export type WebhookDeliveryException = Schemas['WebhookDeliveryException'];
export type WebhookInboundReceipt = Schemas['WebhookInboundReceipt'];
export type WebhookInboundReceiptList = Schemas['WebhookInboundReceiptList'];
export type WebhookInboundTrigger = Schemas['WebhookInboundTrigger'];
export type WebhookInboundTriggerList = Schemas['WebhookInboundTriggerList'];

const base = '/api/webhooks';

let keySequence = 0;

function newIdempotencyKey(prefix: string): string {
  const random =
    typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
      ? crypto.randomUUID()
      : `${Date.now().toString(36)}-${(keySequence += 1).toString(36)}`;
  return `${prefix}-${random}`;
}

function queryString(
  params: Record<string, string | number | undefined | null>,
): string {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') {
      search.set(key, String(value));
    }
  }
  const text = search.toString();
  return text ? `?${text}` : '';
}

const encode = (value: string) => encodeURIComponent(value);
const subscriptionPath = (id: string) => `${base}/subscriptions/${encode(id)}`;
const endpointPath = (id: string) => `${base}/inbound-endpoints/${encode(id)}`;
const deliveryPath = (id: string) => `${base}/deliveries/${encode(id)}`;

async function currentEtag(path: string): Promise<string | null> {
  const { etag } = await requestDetailed<unknown>(path);
  return etag;
}

export const webhooksApi = {
  overview: () => request<WebhookOverview>(base),

  eventCatalogue: () =>
    request<WebhookEventCatalogue>(`${base}/event-catalogue`),

  subscriptions: () =>
    request<WebhookSubscriptionList>(`${base}/subscriptions`),

  createSubscription: (body: WebhookSubscriptionWriteRequest) =>
    request<WebhookSubscription>(`${base}/subscriptions`, {
      method: 'POST',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-subscription'),
      },
      body: JSON.stringify(body),
    }),

  updateSubscription: async (
    subscriptionId: string,
    body: WebhookSubscriptionUpdateRequest,
  ) => {
    const path = subscriptionPath(subscriptionId);
    const etag = await currentEtag(path);
    return request<WebhookSubscription>(path, {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-subscription-update'),
        ...ifMatch(etag),
      },
      body: JSON.stringify(body),
    });
  },

  deleteSubscription: async (subscriptionId: string) => {
    const path = subscriptionPath(subscriptionId);
    const etag = await currentEtag(path);
    return request<void>(path, {
      method: 'DELETE',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-subscription-delete'),
        ...ifMatch(etag),
      },
    });
  },

  subscriptionSecretStatus: (subscriptionId: string) =>
    request<WebhookSecretStatus>(`${subscriptionPath(subscriptionId)}/secret`),

  setSubscriptionSecret: async (
    subscriptionId: string,
    secret: string,
  ) => {
    const path = `${subscriptionPath(subscriptionId)}/secret`;
    const etag = await currentEtag(subscriptionPath(subscriptionId));
    return request<WebhookSecretStatus>(path, {
      method: 'PUT',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-subscription-secret'),
        ...ifMatch(etag),
      },
      body: JSON.stringify({ secret }),
    });
  },

  removeSubscriptionSecret: async (subscriptionId: string) => {
    const path = `${subscriptionPath(subscriptionId)}/secret`;
    const etag = await currentEtag(subscriptionPath(subscriptionId));
    return request<WebhookSecretStatus>(path, {
      method: 'DELETE',
      headers: {
        'Idempotency-Key': newIdempotencyKey(
          'webhook-subscription-secret-remove',
        ),
        ...ifMatch(etag),
      },
    });
  },

  inboundEndpoints: () =>
    request<WebhookInboundEndpointList>(`${base}/inbound-endpoints`),

  createInboundEndpoint: (body: WebhookInboundEndpointWriteRequest) =>
    request<WebhookInboundEndpoint>(`${base}/inbound-endpoints`, {
      method: 'POST',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-endpoint'),
      },
      body: JSON.stringify(body),
    }),

  updateInboundEndpoint: async (
    endpointId: string,
    body: WebhookInboundEndpointUpdateRequest,
  ) => {
    const path = endpointPath(endpointId);
    const etag = await currentEtag(path);
    return request<WebhookInboundEndpoint>(path, {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-endpoint-update'),
        ...ifMatch(etag),
      },
      body: JSON.stringify(body),
    });
  },

  deleteInboundEndpoint: async (endpointId: string) => {
    const path = endpointPath(endpointId);
    const etag = await currentEtag(path);
    return request<void>(path, {
      method: 'DELETE',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-endpoint-delete'),
        ...ifMatch(etag),
      },
    });
  },

  inboundEndpointSecretStatus: (endpointId: string) =>
    request<WebhookSecretStatus>(`${endpointPath(endpointId)}/secret`),

  setInboundEndpointSecret: async (endpointId: string, secret: string) => {
    const path = `${endpointPath(endpointId)}/secret`;
    const etag = await currentEtag(endpointPath(endpointId));
    return request<WebhookSecretStatus>(path, {
      method: 'PUT',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-endpoint-secret'),
        ...ifMatch(etag),
      },
      body: JSON.stringify({ secret }),
    });
  },

  removeInboundEndpointSecret: async (endpointId: string) => {
    const path = `${endpointPath(endpointId)}/secret`;
    const etag = await currentEtag(endpointPath(endpointId));
    return request<WebhookSecretStatus>(path, {
      method: 'DELETE',
      headers: {
        'Idempotency-Key': newIdempotencyKey(
          'webhook-endpoint-secret-remove',
        ),
        ...ifMatch(etag),
      },
    });
  },

  deliveries: (filters: {
    subscriptionId?: string;
    status?: string;
    createdAfter?: string;
    createdBefore?: string;
    cursor?: string;
    limit?: number;
  }) =>
    request<WebhookDeliveryList>(
      `${base}/deliveries${queryString(filters)}`,
    ),

  delivery: (deliveryId: string) =>
    request<WebhookDeliveryDetail>(deliveryPath(deliveryId)),

  retryDelivery: (deliveryId: string) =>
    request<WebhookDeliveryDetail>(`${deliveryPath(deliveryId)}/retry`, {
      method: 'POST',
      headers: {
        'Idempotency-Key': newIdempotencyKey('webhook-delivery-retry'),
      },
      body: JSON.stringify({}),
    }),

  resolveDeliveryException: (exceptionId: string, note: string) =>
    request<WebhookDeliveryException>(
      `${base}/delivery-exceptions/${encode(exceptionId)}/resolve`,
      {
        method: 'POST',
        headers: {
          'Idempotency-Key': newIdempotencyKey('webhook-exception-resolve'),
        },
        body: JSON.stringify({ note }),
      },
    ),

  inboundReceipts: (filters: {
    endpointId?: string;
    status?: string;
    receivedAfter?: string;
    receivedBefore?: string;
    cursor?: string;
    limit?: number;
  }) =>
    request<WebhookInboundReceiptList>(
      `${base}/inbound-receipts${queryString(filters)}`,
    ),

  inboundTriggers: (filters: {
    endpointId?: string;
    status?: string;
    createdAfter?: string;
    createdBefore?: string;
    cursor?: string;
    limit?: number;
  }) =>
    request<WebhookInboundTriggerList>(
      `${base}/inbound-triggers${queryString(filters)}`,
    ),

  retryInboundTrigger: (triggerId: string) =>
    request<WebhookInboundTrigger>(
      `${base}/inbound-triggers/${encode(triggerId)}/retry`,
      {
        method: 'POST',
        headers: {
          'Idempotency-Key': newIdempotencyKey('webhook-trigger-retry'),
        },
        body: JSON.stringify({}),
      },
    ),
};
