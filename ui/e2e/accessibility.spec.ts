import type { Page } from '@playwright/test';
import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import { apiRequest, idempotencyKey, postJson } from './support/browser-api';
import { scan, waitForPage } from './support/a11y';

async function startApprovalRun(
  page: Page,
  base: string,
  projectId: string,
): Promise<string> {
  await page.goto(`${base}/`);
  await waitForPage(page, 'Workflows');
  await page.getByRole('button', { name: /E2E approval workflow/i }).click();
  await expect(
    page.getByRole('heading', { level: 2, name: /E2E approval workflow/i }),
  ).toBeVisible();
  await page.getByLabel('Project').selectOption(projectId);
  await page
    .locator('#workflow-input-brief-topic')
    .fill('Accessibility approval flow');
  await page.getByRole('button', { name: 'Start run' }).click();
  await expect(page).toHaveURL(/\/runs\/[^/]+$/);
  const runId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { name: 'Approval needed' })).toBeVisible();
  return runId;
}

async function scanPages(
  page: Page,
  base: string,
  runId: string,
): Promise<string[]> {
  const findings: string[] = [];

  await page.goto(`${base}/`);
  await waitForPage(page, 'Workflows');
  findings.push(...(await scan(page, 'workflows catalog')));

  await page.getByRole('button', { name: /E2E approval workflow/i }).click();
  await expect(
    page.getByRole('heading', { level: 2, name: /E2E approval workflow/i }),
  ).toBeVisible();
  await page.waitForTimeout(250);
  findings.push(...(await scan(page, 'workflow detail')));

  await page.goto(`${base}/workflow-builder`);
  await waitForPage(page, 'Workflow builder');
  findings.push(...(await scan(page, 'workflow builder')));

  await page.getByRole('button', { name: 'Create draft' }).click();
  const deleteDraftButton = page.getByRole('button', { name: 'Delete draft' });
  await expect(deleteDraftButton).toBeVisible();
  await deleteDraftButton.click();
  const deleteDialog = page.getByRole('dialog', { name: 'Delete draft?' });
  await expect(deleteDialog).toBeVisible();
  findings.push(...(await scan(page, 'workflow builder delete dialog')));
  await deleteDialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(deleteDialog).toBeHidden();
  // Remove the scan draft so later specs start with a clean draft list.
  await deleteDraftButton.click();
  const confirmDeleteDialog = page.getByRole('dialog', { name: 'Delete draft?' });
  await expect(confirmDeleteDialog).toBeVisible();
  await confirmDeleteDialog.getByRole('button', { name: 'Delete draft' }).click();
  await expect(confirmDeleteDialog).toBeHidden();

  await page.goto(`${base}/projects`);
  await waitForPage(page, 'Projects');
  findings.push(...(await scan(page, 'projects list')));

  await page.goto(`${base}/runs`);
  await waitForPage(page, 'Runs');
  findings.push(...(await scan(page, 'runs list')));

  await page.goto(`${base}/runs/${encodeURIComponent(runId)}`);
  await expect(page.getByRole('heading', { name: 'Run details' })).toBeVisible();
  await page.waitForTimeout(400);
  findings.push(...(await scan(page, 'run detail')));

  await page.goto(`${base}/approvals`);
  await waitForPage(page, 'Approvals');
  const pendingApproval = page.locator('.approval-select').first();
  if ((await pendingApproval.count()) > 0) {
    await pendingApproval.click();
    await page.waitForTimeout(250);
  }
  findings.push(...(await scan(page, 'approvals inbox')));

  await page.goto(`${base}/operations`);
  await waitForPage(page, 'Operations today');
  findings.push(...(await scan(page, 'operations today')));

  await page.goto(`${base}/reporting`);
  await waitForPage(page, 'Reports');
  findings.push(...(await scan(page, 'reporting')));

  await page.goto(`${base}/webhooks`);
  await waitForPage(page, 'Webhooks');
  findings.push(...(await scan(page, 'webhooks')));

  await page.goto(`${base}/organizations`);
  await waitForPage(page, 'Organizations');
  findings.push(...(await scan(page, 'organizations')));

  await page.goto(`${base}/organizations/org_local/structure`);
  await waitForPage(page, 'Organization structure');
  findings.push(...(await scan(page, 'organization structure')));

  await page.goto(`${base}/organizations/org_local/workforce`);
  await waitForPage(page, 'Workforce');
  findings.push(...(await scan(page, 'workforce directory')));

  await page.goto(`${base}/organizations/org_local/workforce/agents`);
  await waitForPage(page, 'AI workforce');
  findings.push(...(await scan(page, 'AI workforce')));

  await page.goto(`${base}/organizations/org_local/workforce/positions`);
  await waitForPage(page, 'Positions');
  findings.push(...(await scan(page, 'positions')));

  await page.goto(`${base}/organizations/org_local/governance`);
  await waitForPage(page, 'Governance');
  findings.push(...(await scan(page, 'governance')));

  await page.goto(`${base}/settings`);
  await waitForPage(page, 'Settings');
  await expect(
    page.getByRole('heading', { name: 'Partial host backups' }),
  ).toBeVisible();
  findings.push(...(await scan(page, 'settings')));
  return findings;
}

test('key pages have no serious or critical WCAG 2.2 AA violations in light and dark themes', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const partner = await postJson<{ organizationId: string }>(
    page,
    '/api/organizations',
    {
      name: `Accessibility partner ${suffix}`,
      description: 'Fixture for the organization structure scan.',
    },
  );
  const division = await postJson<{ unitId: string }>(
    page,
    '/api/organizations/org_local/units',
    {
      unitType: 'division',
      name: `Accessibility Division ${suffix}`,
      code: 'A11Y',
      description: 'Fixture for the organization structure scan.',
      effectiveFrom: '2026-01-01',
      changeReason: 'Accessibility scan seed',
    },
  );
  await postJson(page, '/api/organizations/org_local/units', {
    parentUnitId: division.unitId,
    unitType: 'team',
    name: `Accessibility Team ${suffix}`,
    effectiveFrom: '2026-01-01',
  });
  await postJson(page, '/api/organizations/org_local/relationships', {
    targetOrganizationId: partner.organizationId,
    relationshipType: 'partner',
    effectiveFrom: '2026-01-01',
    notes: 'Accessibility scan fixture',
  });
  const member = await postJson<{ memberId: string }>(
    page,
    '/api/organizations/org_local/workforce/members',
    {
      givenName: 'Accessibility',
      familyName: 'Member',
      primaryEngagementType: 'employee',
      employmentStartDate: '2026-01-01',
    },
  );
  await postJson(
    page,
    `/api/organizations/org_local/workforce/members/${member.memberId}/engagements`,
    {
      engagementType: 'employee',
      startDate: '2026-01-01',
      jobTitleText: 'Accessibility analyst',
    },
  );
  await postJson(
    page,
    `/api/organizations/org_local/workforce/members/${member.memberId}/contacts`,
    {
      kind: 'work_email',
      value: 'accessibility@example.test',
      isPrimary: true,
    },
  );
  const agentDefinition = await postJson<{
    definitionId: string;
    rowVersion: number;
  }>(page, '/api/organizations/org_local/workforce/agent-definitions', {
    key: `a11y-agent-${suffix}`,
    name: 'Accessibility agent',
    purpose: 'Fixture for the accessibility scan.',
    definitionVersion: '1.0.0',
  });
  await postJson(
    page,
    `/api/organizations/org_local/workforce/agent-definitions/${agentDefinition.definitionId}/publish`,
    { expectedRowVersion: agentDefinition.rowVersion },
  );
  await postJson(page, '/api/organizations/org_local/workforce/agents', {
    definitionId: agentDefinition.definitionId,
    displayName: 'Accessibility agent',
    effectiveFrom: '2026-01-01',
  });
  const jobDefinition = await postJson<{ jobDefinitionId: string }>(
    page,
    '/api/organizations/org_local/workforce/job-definitions',
    { code: `A11Y-JOB-${suffix.toUpperCase()}`, jobFamily: 'Accessibility' },
  );
  const jobVersion = await postJson<{
    jobVersionId: string;
    rowVersion: number;
  }>(
    page,
    `/api/organizations/org_local/workforce/job-definitions/${jobDefinition.jobDefinitionId}/versions`,
    {
      versionNo: 1,
      title: 'Accessibility analyst',
      level: 'Mid',
      summary: 'Fixture for the accessibility scan.',
      effectiveFrom: '2026-01-01',
      duties: ['Scan pages for accessibility issues'],
    },
  );
  await postJson(
    page,
    `/api/organizations/org_local/workforce/job-definitions/${jobDefinition.jobDefinitionId}/versions/${jobVersion.jobVersionId}/publish`,
    { expectedRowVersion: jobVersion.rowVersion },
  );
  const position = await postJson<{ positionId: string }>(
    page,
    '/api/organizations/org_local/workforce/positions',
    {
      unitId: division.unitId,
      jobDefinitionId: jobDefinition.jobDefinitionId,
      jobVersionId: jobVersion.jobVersionId,
      code: `A11Y-POS-${suffix.toUpperCase()}`,
      titleOverride: 'Accessibility analyst',
      headcount: 1,
      effectiveFrom: '2026-01-01',
    },
  );
  await postJson(
    page,
    `/api/organizations/org_local/workforce/positions/${position.positionId}/assignments`,
    {
      holderKind: 'human',
      humanMemberId: member.memberId,
      assignmentType: 'primary',
      startDate: '2026-01-01',
    },
  );
  await postJson(page, '/api/organizations/org_local/workforce/reporting-lines', {
    reportsKind: 'human',
    reportsHumanMemberId: member.memberId,
    managerKind: 'position',
    managerPositionId: position.positionId,
    relationshipType: 'administrative',
    effectiveFrom: '2026-01-01',
  });
  const role = await postJson<{ orgRoleId: string }>(
    page,
    '/api/organizations/org_local/organizational-roles',
    {
      code: `A11Y-ROLE-${suffix.toUpperCase()}`,
      name: 'Accessibility role',
      description: 'Fixture for the accessibility scan.',
      scopeKind: 'organization',
    },
  );
  const responsibility = await postJson<{ responsibilityId: string }>(
    page,
    '/api/organizations/org_local/responsibilities',
    {
      code: `A11Y-RESP-${suffix.toUpperCase()}`,
      title: 'Accessibility responsibility',
      category: 'operational',
    },
  );
  const authority = await postJson<{ authorityId: string }>(
    page,
    '/api/organizations/org_local/governance/authorities',
    {
      authorityCode: `A11Y-AP-${suffix.toUpperCase()}`,
      title: 'Accessibility approval',
      actionScope: 'accessibility.review',
      requiresHuman: true,
      includeAncestorUnitScopes: false,
    },
  );
  await apiRequest(
    page,
    `/api/organizations/org_local/organizational-roles/${role.orgRoleId}/authorities`,
    'PUT',
    {
      authorities: [
        { authorityId: authority.authorityId, constraintJson: null },
      ],
    },
  );
  await apiRequest(
    page,
    `/api/organizations/org_local/organizational-roles/${role.orgRoleId}/responsibilities`,
    'PUT',
    { responsibilityIds: [responsibility.responsibilityId] },
  );
  await postJson(
    page,
    '/api/organizations/org_local/organizational-roles/assignments',
    {
      orgRoleId: role.orgRoleId,
      holderKind: 'human',
      humanMemberId: member.memberId,
      scopeKind: 'organization',
      effectiveFrom: '2026-01-01',
    },
  );
  await postJson(
    page,
    '/api/organizations/org_local/responsibility-assignments',
    {
      responsibilityId: responsibility.responsibilityId,
      targetKind: 'org_role',
      orgRoleId: role.orgRoleId,
      effectiveFrom: '2026-01-01',
    },
  );
  const project = await postJson<{ projectId: string }>(page, '/api/projects', {
    name: 'Accessibility project',
    description: 'Fixture used for accessibility scans.',
  });
  await postJson(
    page,
    '/api/operations/definition-samples/import',
    { sampleKey: 'professional-services', version: 'v1' },
    idempotencyKey('a11y-import-sample'),
  );
  const party = await postJson<{ partyId: string }>(
    page,
    '/api/operations/parties',
    { displayName: 'Accessibility client', kind: 'organization' },
    idempotencyKey('a11y-party'),
  );
  await postJson(
    page,
    '/api/operations',
    {
      operationTypeKey: 'engagement',
      title: 'Accessibility engagement',
      priority: 'high',
      partyId: party.partyId,
      fields: {
        engagement_summary: 'Accessibility scan fixture',
        service_line: 'advisory',
      },
    },
    idempotencyKey('a11y-operation'),
  );

  const runId = await startApprovalRun(
    page,
    harness.network.baseURL,
    project.projectId,
  );

  const findings: string[] = [];
  await page.emulateMedia({ colorScheme: 'light' });
  findings.push(
    ...(await scanPages(page, harness.network.baseURL, runId)),
  );

  await page.goto(`${harness.network.baseURL}/projects/${project.projectId}`);
  await waitForPage(page, 'Accessibility project');
  findings.push(...(await scan(page, 'project detail (light)')));

  await page.emulateMedia({ colorScheme: 'dark' });
  findings.push(...(await scanPages(page, harness.network.baseURL, runId)));
  await page.goto(`${harness.network.baseURL}/projects/${project.projectId}`);
  await waitForPage(page, 'Accessibility project');
  findings.push(...(await scan(page, 'project detail (dark)')));

  expect(findings, findings.join('\n')).toEqual([]);
});

test('keyboard focus, dialogs and form errors are accessible', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const organizationName = `Accessibility org ${suffix}`;
  const created = await postJson<{ organizationId: string; name: string }>(
    page,
    '/api/organizations',
    { name: organizationName, description: 'Dialog accessibility check.' },
  );
  expect(created.organizationId).toBeTruthy();

  await page.goto(`${harness.network.baseURL}/organizations`);
  await waitForPage(page, 'Organizations');

  // The skip link is the first tab stop and moves focus to the main content.
  await page.evaluate(() => {
    (document.activeElement as HTMLElement | null)?.blur();
  });
  await page.keyboard.press('Tab');
  const skipLink = page.getByRole('link', { name: 'Skip to main content' });
  await expect(skipLink).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.locator('#main-content')).toBeFocused();

  // A confirmation dialog is labelled, traps focus and returns focus on Escape.
  const disableButton = page.getByRole('button', {
    name: 'Disable organization',
    exact: true,
  });
  await expect(disableButton).toBeVisible();
  await disableButton.focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', {
    name: `Disable ${organizationName}?`,
  });
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAttribute('aria-modal', 'true');
  expect(
    await dialog.evaluate((element) => element.contains(document.activeElement)),
  ).toBe(true);

  const dialogFindings = await scan(page, 'organization confirmation dialog');
  expect(dialogFindings, dialogFindings.join('\n')).toEqual([]);

  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(disableButton).toBeFocused();

  // A required field surfaces its error through an accessible alert.
  const project = await postJson<{ projectId: string }>(page, '/api/projects', {
    name: `Accessibility form project ${suffix}`,
  });
  await page.goto(`${harness.network.baseURL}/`);
  await waitForPage(page, 'Workflows');
  await page.getByRole('button', { name: /E2E approval workflow/i }).click();
  await expect(
    page.getByRole('heading', { level: 2, name: /E2E approval workflow/i }),
  ).toBeVisible();
  await page.getByLabel('Project').selectOption(project.projectId);
  await page.getByRole('button', { name: 'Start run' }).click();
  await expect(page.getByRole('alert').first()).toContainText(/topic|required/i);

  // Focus-visible outline is present on keyboard focus.
  await page.keyboard.press('Tab');
  await expect
    .poll(async () =>
      page.evaluate(() => {
        const active = document.activeElement as HTMLElement | null;
        if (!active) {
          return 'missing';
        }
        const style = getComputedStyle(active);
        return `${style.outlineStyle}:${style.outlineWidth}`;
      }),
    )
    .not.toBe('none:0px');

  // Reduced-motion preference is honoured by the stylesheet.
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await expect
    .poll(async () =>
      page.evaluate(() => {
        const button = document.querySelector('button');
        return button
          ? getComputedStyle(button).transitionDuration
          : 'missing';
      }),
    )
    .toBe('0s');
});

test('key pages do not overflow horizontally at mobile, tablet and desktop widths', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const routes: Array<{ path: string; heading: string }> = [
    { path: '/', heading: 'Workflows' },
    { path: '/workflow-builder', heading: 'Workflow builder' },
    { path: '/projects', heading: 'Projects' },
    { path: '/runs', heading: 'Runs' },
    { path: '/approvals', heading: 'Approvals' },
    { path: '/operations', heading: 'Operations today' },
    { path: '/reporting', heading: 'Reports' },
    { path: '/organizations', heading: 'Organizations' },
    {
      path: '/organizations/org_local/workforce',
      heading: 'Workforce',
    },
    {
      path: '/organizations/org_local/workforce/agents',
      heading: 'AI workforce',
    },
    {
      path: '/organizations/org_local/workforce/positions',
      heading: 'Positions',
    },
    {
      path: '/organizations/org_local/governance',
      heading: 'Governance',
    },
    { path: '/settings', heading: 'Settings' },
  ];
  const failures: string[] = [];
  for (const width of [320, 360, 768, 1280]) {
    await page.setViewportSize({ width, height: 900 });
    for (const route of routes) {
      await page.goto(`${harness.network.baseURL}${route.path}`);
      await waitForPage(page, route.heading);
      const overflow = await page.evaluate(() => ({
        scrollWidth: document.documentElement.scrollWidth,
        innerWidth: window.innerWidth,
      }));
      if (overflow.scrollWidth > overflow.innerWidth + 1) {
        failures.push(
          `${route.path} at ${width}px: scrollWidth ${overflow.scrollWidth} > ${overflow.innerWidth}`,
        );
      }
    }
  }
  expect(failures, failures.join('\n')).toEqual([]);
});
