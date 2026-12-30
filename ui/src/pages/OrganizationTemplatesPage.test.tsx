import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { OrganizationTemplatesPage } from './OrganizationTemplatesPage';
import { testOrganization, timestamp } from '../components/workforce/testFixtures';

function renderTemplatesPage() {
  return render(
    <MemoryRouter
      initialEntries={['/organizations/org_alpha/templates']}
    >
      <Routes>
        <Route
          path="/organizations/:organizationId/templates"
          element={<OrganizationTemplatesPage />}
        />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('OrganizationTemplatesPage', () => {
  it('browses, authors, adopts, previews, approves and applies a template update', async () => {
    const user = userEvent.setup();
    const template = {
      templateId: 'tpl_1',
      ownerOrganizationId: 'org_alpha',
      key: 'ops',
      name: 'Operations template',
      description: 'Starter structure',
      visibility: 'private',
      status: 'active',
      latestPublishedVersionNo: 1,
      createdAt: timestamp,
      updatedAt: timestamp,
      rowVersion: 1,
    };
    const versions = [
      {
        templateVersionId: 'ver_pub',
        templateId: 'tpl_1',
        versionNo: 1,
        status: 'published',
        changelog: 'First version',
        contentHash: 'a'.repeat(64),
        publishedAt: timestamp,
        publishedByPrincipalId: 'u_owner',
        createdAt: timestamp,
        rowVersion: 1,
      },
      {
        templateVersionId: 'ver_draft',
        templateId: 'tpl_1',
        versionNo: 2,
        status: 'draft',
        changelog: 'Second version',
        contentHash: null as string | null,
        publishedAt: null as string | null,
        publishedByPrincipalId: null as string | null,
        createdAt: timestamp,
        rowVersion: 1,
      },
    ];
    const templates = [template];
    const adoptions: unknown[] = [];
    const proposals: {
      proposalId: string;
      organizationId: string;
      adoptionId: string;
      fromVersionId: string;
      toVersionId: string;
      status: string;
      diffSummaryJson: string | null;
      createdByPrincipalId: string;
      approvedByPrincipalId: string | null;
      createdAt: string;
      decidedAt: string | null;
      rowVersion: number;
    }[] = [];
    const content = {
      units: [
        {
          elementKey: 'ops',
          parentElementKey: null,
          name: 'Operations',
          unitType: 'department',
          sortOrder: 0,
          isRequired: true,
        },
      ],
      jobs: [],
      positions: [],
      roles: [],
      responsibilities: [],
      unitResponsibilities: [],
      positionResponsibilities: [],
      roleResponsibilities: [],
      workforceRequirements: [],
      policyAssociations: [],
      workflowAssociations: [],
      scheduleExpectations: [],
    };
    const diff = [
      {
        kind: 'unit',
        elementKey: 'support',
        change: 'added',
        field: 'units',
        before: null,
        after: 'Support',
      },
    ];

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const base = url.split('?')[0];
      if (base === '/api/organizations' && method === 'GET') {
        return Promise.resolve(
          reply([
            testOrganization([
              'organization.read',
              'organization.template.read',
              'organization.template.manage',
            ]),
          ]),
        );
      }
      if (
        base === '/api/organizations/org_alpha/templates' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', templates }),
        );
      }
      if (
        base === '/api/organizations/org_alpha/templates' &&
        method === 'POST'
      ) {
        const body = JSON.parse(String(init?.body)) as { key: string; name: string };
        const created = {
          ...template,
          templateId: 'tpl_2',
          key: body.key,
          name: body.name,
        };
        templates.push(created);
        return Promise.resolve(reply(created, 201));
      }
      if (
        base === '/api/organizations/org_alpha/template-adoptions' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', adoptions }),
        );
      }
      if (
        base === '/api/organizations/org_alpha/templates/tpl_1/versions' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', templateId: 'tpl_1', versions }),
        );
      }
      if (
        base === '/api/organizations/org_alpha/templates/tpl_2/versions' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', templateId: 'tpl_2', versions: [] }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/templates/tpl_1/versions/ver_draft/content' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            templateId: 'tpl_1',
            templateVersionId: 'ver_draft',
            content,
          }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/templates/tpl_1/versions/ver_pub/content' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({
            organizationId: 'org_alpha',
            templateId: 'tpl_1',
            templateVersionId: 'ver_pub',
            content,
          }),
        );
      }
      if (
        base ===
          '/api/organizations/org_alpha/templates/tpl_1/versions/ver_draft/content' &&
        method === 'PUT'
      ) {
        const updated = { ...versions[1], rowVersion: 2 };
        versions[1] = updated;
        return Promise.resolve(reply(updated));
      }
      if (
        base ===
          '/api/organizations/org_alpha/templates/tpl_1/versions/ver_draft/publish' &&
        method === 'POST'
      ) {
        const published = {
          ...versions[1],
          status: 'published',
          contentHash: 'b'.repeat(64),
          publishedAt: timestamp,
          publishedByPrincipalId: 'u_owner',
          rowVersion: 3,
        };
        versions[1] = published;
        return Promise.resolve(reply(published));
      }
      if (
        base === '/api/organizations/org_alpha/template-adoptions' &&
        method === 'POST'
      ) {
        const body = JSON.parse(String(init?.body)) as { templateVersionId: string };
        const adoption = {
          adoptionId: 'adopt_1',
          organizationId: 'org_alpha',
          templateVersionId: body.templateVersionId,
          templateId: 'tpl_1',
          adoptedAt: timestamp,
          adoptedByPrincipalId: 'u_owner',
          status: 'active',
          rowVersion: 1,
        };
        adoptions.push(adoption);
        return Promise.resolve(reply(adoption, 201));
      }
      if (
        base === '/api/organizations/org_alpha/template-update-proposals' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          reply({ organizationId: 'org_alpha', proposals }),
        );
      }
      if (
        base === '/api/organizations/org_alpha/template-update-proposals' &&
        method === 'POST'
      ) {
        const proposal = {
          proposalId: 'prop_1',
          organizationId: 'org_alpha',
          adoptionId: 'adopt_1',
          fromVersionId: 'ver_pub',
          toVersionId: 'ver_draft',
          status: 'draft',
          diffSummaryJson: null,
          createdByPrincipalId: 'u_owner',
          approvedByPrincipalId: null,
          createdAt: timestamp,
          decidedAt: null,
          rowVersion: 1,
        };
        proposals.push(proposal);
        return Promise.resolve(reply(proposal, 201));
      }
      if (
        base ===
          '/api/organizations/org_alpha/template-update-proposals/prop_1/preview' &&
        method === 'POST'
      ) {
        const previewed = { ...proposals[0], status: 'previewed', rowVersion: 2 };
        proposals[0] = previewed;
        return Promise.resolve(reply({ proposal: previewed, diff }));
      }
      if (
        base ===
          '/api/organizations/org_alpha/template-update-proposals/prop_1/approve' &&
        method === 'POST'
      ) {
        const approved = {
          ...proposals[0],
          status: 'approved',
          approvedByPrincipalId: 'u_owner',
          decidedAt: timestamp,
          rowVersion: 3,
        };
        proposals[0] = approved;
        return Promise.resolve(reply(approved));
      }
      if (
        base ===
          '/api/organizations/org_alpha/template-update-proposals/prop_1/apply' &&
        method === 'POST'
      ) {
        const applied = { ...proposals[0], status: 'applied', rowVersion: 4 };
        proposals[0] = applied;
        return Promise.resolve(
          reply({
            proposal: applied,
            instantiation: {
              instantiation: {
                instantiationId: 'run_1',
                organizationId: 'org_alpha',
                adoptionId: 'adopt_1',
                templateVersionId: 'ver_draft',
                mode: 'update_proposal',
                startedAt: timestamp,
                completedAt: timestamp,
                status: 'applied',
                summaryJson: null,
                actorPrincipalId: 'u_owner',
              },
              created: [],
              staffingNeeds: [],
            },
            appliedDiff: diff,
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderTemplatesPage();

    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Templates' })).toBeVisible(),
    );
    expect(
      await screen.findByRole('option', { name: /Operations template \(ops\)/ }),
    ).toBeInTheDocument();
    const contentBox = await screen.findByLabelText('Draft content JSON');
    const edited = {
      ...content,
      units: [
        ...content.units,
        {
          elementKey: 'support',
          parentElementKey: 'ops',
          name: 'Support',
          unitType: 'team',
          sortOrder: 1,
          isRequired: true,
        },
      ],
    };
    fireEvent.change(contentBox, {
      target: { value: JSON.stringify(edited, null, 2) },
    });
    await user.click(screen.getByRole('button', { name: 'Save draft content' }));
    expect(await screen.findByText('Draft content saved.')).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Publish version' }));
    expect(await screen.findByText('Template version published.')).toBeVisible();
    expect(await screen.findByText('b'.repeat(64))).toBeVisible();

    await user.selectOptions(screen.getByLabelText('Version'), 'ver_pub');
    await user.click(screen.getByRole('button', { name: 'Adopt version' }));
    expect(await screen.findByText('Template version adopted.')).toBeVisible();
    expect(await screen.findByText(/ver_pub · active/)).toBeVisible();

    await user.click(
      screen.getByRole('button', { name: 'Create update proposal' }),
    );
    expect(
      await screen.findByText('Template update proposal created.'),
    ).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Preview update' }));
    expect(await screen.findByText('Update proposal previewed.')).toBeVisible();
    const diffList = await screen.findByRole('list', {
      name: 'Update proposal diff',
    });
    expect(within(diffList).getByText(/unit support · added/)).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Approve update' }));
    expect(await screen.findByText('Update proposal approved.')).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Apply update' }));
    const dialog = await screen.findByRole('dialog', {
      name: 'Apply update proposal?',
    });
    expect(
      within(dialog).getByText(/unit support · added/),
    ).toBeVisible();
    await user.click(
      within(dialog).getByRole('button', { name: 'Apply update' }),
    );
    expect(await screen.findByText('Update proposal applied.')).toBeVisible();

    await user.type(screen.getByLabelText('Template key'), 'support');
    await user.type(screen.getByLabelText('Template name'), 'Support template');
    await user.click(screen.getByRole('button', { name: 'Create template' }));
    expect(await screen.findByText('Template created.')).toBeVisible();
    expect(
      await screen.findByRole('option', { name: /Support template \(support\)/ }),
    ).toBeInTheDocument();
  });

  it('applies an approved proposal after reload using its stored diff summary', async () => {
    const user = userEvent.setup();
    const template = {
      templateId: 'tpl_1',
      ownerOrganizationId: 'org_alpha',
      key: 'ops',
      name: 'Operations template',
      description: 'Starter structure',
      visibility: 'private',
      status: 'active',
      latestPublishedVersionNo: 1,
      createdAt: timestamp,
      updatedAt: timestamp,
      rowVersion: 1,
    };
    const version = {
      templateVersionId: 'ver_pub',
      templateId: 'tpl_1',
      versionNo: 1,
      status: 'published',
      changelog: 'First version',
      contentHash: 'a'.repeat(64),
      publishedAt: timestamp,
      publishedByPrincipalId: 'u_owner',
      createdAt: timestamp,
      rowVersion: 1,
    };
    const adoption = {
      adoptionId: 'adopt_1',
      organizationId: 'org_alpha',
      templateVersionId: 'ver_pub',
      templateId: 'tpl_1',
      adoptedAt: timestamp,
      adoptedByPrincipalId: 'u_owner',
      status: 'active',
      rowVersion: 1,
    };
    const diff = [
      {
        kind: 'unit',
        elementKey: 'support',
        change: 'added',
        field: 'units',
        before: null,
        after: 'Support',
      },
    ];
    const proposals = [
      {
        proposalId: 'prop_1',
        organizationId: 'org_alpha',
        adoptionId: 'adopt_1',
        fromVersionId: 'ver_pub',
        toVersionId: 'ver_next',
        status: 'approved',
        diffSummaryJson: JSON.stringify({ diff }),
        createdByPrincipalId: 'u_owner',
        approvedByPrincipalId: 'u_owner',
        createdAt: timestamp,
        decidedAt: timestamp,
        rowVersion: 3,
      },
    ];
    let applyCalls = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        const base = url.split('?')[0];
        if (base === '/api/organizations' && method === 'GET') {
          return Promise.resolve(
            reply([
              testOrganization([
                'organization.read',
                'organization.template.read',
                'organization.template.manage',
              ]),
            ]),
          );
        }
        if (
          base === '/api/organizations/org_alpha/templates' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', templates: [template] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/template-adoptions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', adoptions: [adoption] }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/template-update-proposals' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({ organizationId: 'org_alpha', proposals }),
          );
        }
        if (
          base === '/api/organizations/org_alpha/templates/tpl_1/versions' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              templateId: 'tpl_1',
              versions: [version],
            }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/templates/tpl_1/versions/ver_pub/content' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply({
              organizationId: 'org_alpha',
              templateId: 'tpl_1',
              templateVersionId: 'ver_pub',
              content: {
                units: [],
                jobs: [],
                positions: [],
                roles: [],
                responsibilities: [],
                unitResponsibilities: [],
                positionResponsibilities: [],
                roleResponsibilities: [],
                workforceRequirements: [],
                policyAssociations: [],
                workflowAssociations: [],
                scheduleExpectations: [],
              },
            }),
          );
        }
        if (
          base ===
            '/api/organizations/org_alpha/template-update-proposals/prop_1/apply' &&
          method === 'POST'
        ) {
          applyCalls += 1;
          const applied = {
            ...proposals[0],
            status: 'applied',
            rowVersion: 4,
          };
          proposals[0] = applied;
          return Promise.resolve(
            reply({
              proposal: applied,
              instantiation: {
                instantiation: {
                  instantiationId: 'run_1',
                  organizationId: 'org_alpha',
                  adoptionId: 'adopt_1',
                  templateVersionId: 'ver_next',
                  mode: 'update_proposal',
                  startedAt: timestamp,
                  completedAt: timestamp,
                  status: 'applied',
                  summaryJson: null,
                  actorPrincipalId: 'u_owner',
                },
                created: [],
                staffingNeeds: [],
              },
              appliedDiff: diff,
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderTemplatesPage();
    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Templates' })).toBeVisible(),
    );
    await user.click(
      await screen.findByRole('button', { name: 'Apply update' }),
    );
    const dialog = await screen.findByRole('dialog', {
      name: 'Apply update proposal?',
    });
    expect(
      within(dialog).getByText(/unit support · added/),
    ).toBeVisible();
    await user.click(
      within(dialog).getByRole('button', { name: 'Apply update' }),
    );
    expect(await screen.findByText('Update proposal applied.')).toBeVisible();
    expect(applyCalls).toBe(1);
  });
});
