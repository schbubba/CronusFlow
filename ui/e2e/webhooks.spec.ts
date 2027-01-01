import { createHmac } from 'node:crypto';
import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import {
  apiRequest,
  getJson,
  idempotencyKey,
  postJson,
} from './support/browser-api';
import { expectAxePass } from './support/a11y';

test('webhook management, secret rotation and inbound history work end to end', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const base = harness.network.baseURL;
  const suffix = Date.now().toString(36);
  const projectName = `E2E webhooks project ${suffix}`;
  const identityName = `E2E webhook identity ${suffix}`;
  const subscriptionName = `E2E receiver ${suffix}`;
  const renamedSubscription = `E2E receiver updated ${suffix}`;
  const subscriptionSecret = `subscription-secret-${suffix}`;
  const rotatedSecret = `subscription-rotated-${suffix}`;
  const endpointName = `E2E inbound ${suffix}`;
  const endpointSecret = `endpoint-secret-${suffix}`;
  const eventId = `evt_inbound_${suffix}`;

  const project = await postJson<{ projectId: string }>(
    page,
    '/api/projects',
    { name: projectName, description: 'Webhook browser E2E project.' },
    idempotencyKey('webhook-project'),
  );
  const serviceIdentity = await postJson<{ serviceIdentityId: string }>(
    page,
    '/api/organizations/org_local/service-identities',
    {
      name: identityName,
      description: 'Runs inbound webhook workflow triggers.',
      roles: ['viewer'],
      scopes: ['read', 'run'],
    },
    idempotencyKey('webhook-identity'),
  );
  await apiRequest(
    page,
    `/api/projects/${encodeURIComponent(project.projectId)}/service-identities/${encodeURIComponent(
      serviceIdentity.serviceIdentityId,
    )}`,
    'PUT',
    { roles: ['contributor'] },
  );

  await page.goto(`${base}/webhooks`);
  await expect(
    page.getByRole('heading', { level: 1, name: 'Webhooks' }),
  ).toBeVisible();
  await expect(page.getByRole('tab', { name: 'Subscriptions' })).toBeVisible();
  await expectAxePass(page, 'webhooks overview');

  // Empty delivery and inbound history states.
  await page.getByRole('tab', { name: 'Deliveries' }).click();
  await expect(
    page.getByText('No deliveries match these filters.'),
  ).toBeVisible();
  await page.getByRole('tab', { name: 'Inbound history' }).click();
  await expect(
    page.getByText('No inbound receipts match these filters.'),
  ).toBeVisible();
  await expect(
    page.getByText('No inbound trigger jobs match these filters.'),
  ).toBeVisible();

  // Create a subscription and set, rotate and remove its signing secret.
  await page.getByRole('tab', { name: 'Subscriptions' }).click();
  await expect(
    page.getByText('No webhook subscriptions yet.'),
  ).toBeVisible();
  await page.getByLabel('Subscription name').fill(subscriptionName);
  await page.getByLabel('Target URL').fill('https://example.com/cronusflow/hook');
  await page.getByRole('checkbox', { name: /run\.queued/ }).check();
  await page.getByRole('button', { name: 'Create subscription' }).click();
  await expect(page.getByText('Subscription created.')).toBeVisible();
  await expect(
    page.getByRole('heading', { level: 3, name: subscriptionName }),
  ).toBeVisible();

  const secretGroup = page.getByRole('group', {
    name: `Secret for ${subscriptionName}`,
  });
  await expect(secretGroup).toContainText('Secret status:');
  const subscriptionSecretInput = page.getByLabel(
    `Signing secret for ${subscriptionName}`,
  );
  await subscriptionSecretInput.fill(subscriptionSecret);
  await page
    .getByRole('button', { name: `Set secret for ${subscriptionName}` })
    .click();
  await expect(page.getByText('Secret saved.')).toBeVisible();
  await expect(subscriptionSecretInput).toHaveValue('');
  await expect(secretGroup).toContainText('Secret status: Set');

  await subscriptionSecretInput.fill(rotatedSecret);
  await page
    .getByRole('button', { name: `Rotate secret for ${subscriptionName}` })
    .click();
  await expect(page.getByText('Secret rotated.')).toBeVisible();
  await expect(subscriptionSecretInput).toHaveValue('');
  const visibleAfterRotation = await page.locator('body').innerText();
  expect(visibleAfterRotation).not.toContain(subscriptionSecret);
  expect(visibleAfterRotation).not.toContain(rotatedSecret);

  await page.getByRole('button', { name: `Edit ${subscriptionName}` }).click();
  await page.getByLabel('Edit subscription name').fill(renamedSubscription);
  await page.getByRole('button', { name: 'Save subscription' }).click();
  await expect(
    page.getByText(`Subscription ${renamedSubscription} updated.`),
  ).toBeVisible();
  await page.getByRole('button', { name: `Disable ${renamedSubscription}` }).click();
  await expect(page.getByText('Subscription disabled.')).toBeVisible();
  await page.getByRole('button', { name: `Delete ${renamedSubscription}` }).click();
  const deleteSubscriptionDialog = page.getByRole('dialog', {
    name: 'Delete subscription?',
  });
  await expect(deleteSubscriptionDialog).toBeVisible();
  await deleteSubscriptionDialog
    .getByRole('button', { name: 'Delete subscription' })
    .click();
  await expect(page.getByText('Subscription deleted.')).toBeVisible();
  await expect(
    page.getByText('No webhook subscriptions yet.'),
  ).toBeVisible();

  // Create an inbound endpoint, map the required workflow input and set its secret.
  await page.getByRole('tab', { name: 'Inbound endpoints' }).click();
  await expect(
    page.getByText('No inbound webhook endpoints yet.'),
  ).toBeVisible();
  await page.getByLabel('Endpoint name').fill(endpointName);
  await page.getByLabel('Project').selectOption(project.projectId);
  await page
    .getByLabel('Published workflow version')
    .selectOption('e2e-approval@1.0.0');
  await page
    .getByLabel('Service identity')
    .selectOption(serviceIdentity.serviceIdentityId);
  await expect(page.getByLabel('JSON Pointer for brief')).toHaveValue('/brief');
  await page.getByRole('button', { name: 'Create inbound endpoint' }).click();
  await expect(page.getByText('Inbound endpoint created.')).toBeVisible();
  await expect(
    page.getByRole('heading', { level: 3, name: endpointName }),
  ).toBeVisible();

  const endpointSecretInput = page.getByLabel(`Signing secret for ${endpointName}`);
  await endpointSecretInput.fill(endpointSecret);
  await page
    .getByRole('button', { name: `Set secret for ${endpointName}` })
    .click();
  await expect(page.getByText('Secret saved.')).toBeVisible();
  await expect(endpointSecretInput).toHaveValue('');
  const endpointCard = page.locator('li').filter({ hasText: endpointName });
  const endpointId = await endpointCard
    .getByLabel(`Receiver route for ${endpointName}`)
    .inputValue()
    .then((route) => route.split('/').pop() ?? '');
  expect(endpointId).toBeTruthy();
  const routeValue = await page
    .getByLabel(`Receiver route for ${endpointName}`)
    .inputValue();
  expect(routeValue).toContain(`/api/webhooks/inbound/${endpointId}`);
  const visibleAfterEndpointSecret = await page.locator('body').innerText();
  expect(visibleAfterEndpointSecret).not.toContain(endpointSecret);

  // Send a real signed inbound event through the public receiver.
  const rawBody = JSON.stringify({
    brief: { topic: `Inbound webhook brief ${suffix}` },
  });
  const timestamp = Math.floor(Date.now() / 1000).toString();
  const signature = createHmac('sha256', endpointSecret)
    .update(`${timestamp}.${rawBody}`)
    .digest('hex');
  const inboundResponse = await page.evaluate(
    async ({ id, body, headers }) => {
      const response = await fetch(`/api/webhooks/inbound/${encodeURIComponent(id)}`, {
        method: 'POST',
        headers,
        body,
      });
      return { status: response.status, text: await response.text() };
    },
    {
      id: endpointId,
      body: rawBody,
      headers: {
        'Content-Type': 'application/json',
        'X-StoryForge-Event-Id': eventId,
        'X-StoryForge-Timestamp': timestamp,
        'X-StoryForge-Signature': `sha256=${signature}`,
      },
    },
  );
  expect(inboundResponse.status, inboundResponse.text).toBe(202);
  const accepted = JSON.parse(inboundResponse.text) as {
    receiptId?: string;
    triggerId?: string;
  };
  expect(accepted.triggerId).toBeTruthy();

  type TriggerList = {
    items: Array<{
      triggerId: string;
      status: string;
      runId?: string | null;
      lastError?: string | null;
    }>;
  };
  await expect
    .poll(
      async () => {
        const response = await getJson<TriggerList>(
          page,
          `/api/webhooks/inbound-triggers?endpointId=${encodeURIComponent(
            endpointId,
          )}&limit=50`,
        );
        const trigger = response.items.find(
          (item) => item.triggerId === accepted.triggerId,
        );
        return trigger
          ? `${trigger.status}:${trigger.runId ?? ''}:${trigger.lastError ?? ''}`
          : '';
      },
      { timeout: 30_000 },
    )
    .toMatch(/^succeeded:run_/);

  // Inbound history shows the receipt and the successful trigger with its run link.
  await page.getByRole('tab', { name: 'Inbound history' }).click();
  const receiptCard = page.locator('li').filter({ hasText: eventId }).first();
  await expect(receiptCard).toContainText('Accepted');
  await expect(
    page.getByRole('link', { name: /Open run run_/ }),
  ).toBeVisible();
  await expectAxePass(page, 'webhooks inbound history');
  await page.getByRole('tab', { name: 'Deliveries' }).click();
  await expectAxePass(page, 'webhooks deliveries');

  // Clean up the endpoint through the UI.
  await page.getByRole('tab', { name: 'Inbound endpoints' }).click();
  await page.getByRole('button', { name: `Delete ${endpointName}` }).click();
  const deleteEndpointDialog = page.getByRole('dialog', {
    name: 'Delete inbound endpoint?',
  });
  await expect(deleteEndpointDialog).toBeVisible();
  await deleteEndpointDialog
    .getByRole('button', { name: 'Delete inbound endpoint' })
    .click();
  await expect(page.getByText('Inbound endpoint deleted.')).toBeVisible();
});
