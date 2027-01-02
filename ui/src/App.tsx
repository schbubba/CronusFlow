import { useEffect, useState } from 'react';
import { Route, Routes, useLocation } from 'react-router-dom';
import { api, ApiError, type Me } from './api/client';
import { onSessionExpired } from './api/session';
import { SessionPermissionsProvider } from './lib/sessionPermissions';
import { OrganizationProvider } from './lib/organizationContext';
import { ErrorBoundary } from './components/shared/ErrorBoundary';
import { LoadingState } from './components/shared/Feedback';
import { Layout } from './components/shared/Layout';
import { ApprovalsPage } from './pages/ApprovalsPage';
import { ArtifactsPage } from './pages/ArtifactsPage';
import { BatchPage } from './pages/BatchPage';
import { BatchesPage } from './pages/BatchesPage';
import { CalendarPage } from './pages/CalendarPage';
import { EmailPage } from './pages/EmailPage';
import { CatalogPage } from './pages/CatalogPage';
import { DecisionsPage } from './pages/DecisionsPage';
import { DefinitionsPage } from './pages/DefinitionsPage';
import { HostedAuthRoute } from './pages/HostedAuthRoute';
import { LoginPage } from './pages/LoginPage';
import { SupportConsentRoute } from './pages/SupportConsentRoute';
import { NotFoundPage } from './pages/NotFoundPage';
import { OperationDetailPage } from './pages/OperationDetailPage';
import { OperationsCalendarsPage } from './pages/OperationsCalendarsPage';
import { OperationsIntegrationsPage } from './pages/OperationsIntegrationsPage';
import { OperationsReportsPage } from './pages/OperationsReportsPage';
import { OperationsResourcesPage } from './pages/OperationsResourcesPage';
import { OperationsTodayPage } from './pages/OperationsTodayPage';
import { OrganizationGovernancePage } from './pages/OrganizationGovernancePage';
import { OrganizationStructurePage } from './pages/OrganizationStructurePage';
import { OrganizationTemplatesPage } from './pages/OrganizationTemplatesPage';
import { WorkforceAgentsPage } from './pages/WorkforceAgentsPage';
import { WorkforcePage } from './pages/WorkforcePage';
import { WorkforcePositionsPage } from './pages/WorkforcePositionsPage';
import { OrganizationsPage } from './pages/OrganizationsPage';
import { ProjectPage } from './pages/ProjectPage';
import { ProjectsPage } from './pages/ProjectsPage';
import { QueueDetailPage } from './pages/QueueDetailPage';
import { QueuesPage } from './pages/QueuesPage';
import { ReportingPage } from './pages/ReportingPage';
import { RulesFailuresPage } from './pages/RulesFailuresPage';
import { SetupPage } from './pages/SetupPage';
import { RunPage } from './pages/RunPage';
import { RunsPage } from './pages/RunsPage';
import { SettingsPage } from './pages/SettingsPage';
import { WebhooksPage } from './pages/WebhooksPage';
import { WorkflowBuilderPage } from './pages/WorkflowBuilderPage';
import { WorkItemDetailPage } from './pages/WorkItemDetailPage';
import { WorkItemsPage } from './pages/WorkItemsPage';

interface AuthState {
  status: 'loading' | 'login' | 'hosted' | 'ready';
  expired: boolean;
  hostedState?: 'sign-in' | 'expired';
}

function AppContent() {
  const location = useLocation();
  const [auth, setAuth] = useState<AuthState>({ status: 'loading', expired: false });
  const [identity, setIdentity] = useState<Me | null>(null);
  const setup = location.pathname === '/setup';
  const hostedAuth = location.pathname === '/hosted-auth';
  const supportConsentGrantId = location.pathname.startsWith('/support-consent/')
    ? decodeURIComponent(location.pathname.slice('/support-consent/'.length))
    : null;

  useEffect(() => {
    if (setup || hostedAuth || supportConsentGrantId !== null) {
      return;
    }

    const unsubscribe = onSessionExpired(() => {
      setIdentity(null);
      setAuth((current) =>
        current.status === 'login'
          ? current
          : { status: 'login', expired: true },
      );
    });
    api
      .me()
      .then((me) => {
        setIdentity(me);
        setAuth((current) =>
          current.status === 'login'
            ? current
            : { status: 'ready', expired: false },
        );
      })
      .catch((error: unknown) => {
        setIdentity(null);
        setAuth((current) => {
          if (current.status === 'login') {
            return current;
          }
          if (
            error instanceof ApiError &&
            (error.code === 'hosted_auth_required' || error.code === 'hosted_session_expired')
          ) {
            return {
              status: 'hosted',
              expired: error.code === 'hosted_session_expired',
              hostedState:
                error.code === 'hosted_session_expired' ? 'expired' : 'sign-in',
            };
          }
          return error instanceof ApiError && error.status === 401
            ? { status: 'login', expired: false }
            : { status: 'ready', expired: false };
        });
      });
    return unsubscribe;
  }, [hostedAuth, setup, supportConsentGrantId]);

  if (setup) {
    return <SetupPage />;
  }

  if (hostedAuth) {
    return <HostedAuthRoute />;
  }

  if (supportConsentGrantId !== null) {
    return <SupportConsentRoute grantId={supportConsentGrantId} />;
  }

  if (auth.status === 'hosted') {
    return <HostedAuthRoute forcedState={auth.hostedState} />;
  }

  if (auth.status === 'loading') {
    return (
      <main className="connect error-shell">
        <LoadingState label="Checking the host session…" />
      </main>
    );
  }

  if (auth.status === 'login') {
    return (
      <LoginPage
        notice={
          auth.expired ? 'Your session expired. Sign in again to continue.' : null
        }
      />
    );
  }

  return (
    <SessionPermissionsProvider identity={identity}>
      <OrganizationProvider
        identity={identity}
        onIdentityChange={(next) => setIdentity(next)}
      >
        <Routes>
          <Route element={<Layout />}>
            <Route index element={<CatalogPage />} />
            <Route path="workflow-builder" element={<WorkflowBuilderPage />} />
            <Route path="projects" element={<ProjectsPage />} />
            <Route path="projects/:projectId" element={<ProjectPage />} />
            <Route path="artifacts" element={<ArtifactsPage />} />
            <Route path="runs" element={<RunsPage />} />
            <Route path="runs/:runId" element={<RunPage />} />
            <Route path="approvals" element={<ApprovalsPage />} />
            <Route path="batches" element={<BatchesPage />} />
            <Route path="batches/:batchId" element={<BatchPage />} />
            <Route path="calendar" element={<CalendarPage />} />
            <Route path="email" element={<EmailPage />} />
            <Route path="operations" element={<OperationsTodayPage />} />
            <Route path="operations/work-items" element={<WorkItemsPage />} />
            <Route
              path="operations/work-items/:workItemId"
              element={<WorkItemDetailPage />}
            />
            <Route path="operations/queues" element={<QueuesPage />} />
            <Route
              path="operations/queues/:queueId"
              element={<QueueDetailPage />}
            />
            <Route path="operations/decisions" element={<DecisionsPage />} />
            <Route path="operations/definitions" element={<DefinitionsPage />} />
            <Route path="operations/rules" element={<RulesFailuresPage />} />
            <Route
              path="operations/calendars"
              element={<OperationsCalendarsPage />}
            />
            <Route
              path="operations/resources"
              element={<OperationsResourcesPage />}
            />
            <Route
              path="operations/integrations"
              element={<OperationsIntegrationsPage />}
            />
            <Route
              path="operations/reports"
              element={<OperationsReportsPage />}
            />
            <Route
              path="operations/:operationId"
              element={<OperationDetailPage />}
            />
            <Route path="reporting" element={<ReportingPage />} />
            <Route path="webhooks" element={<WebhooksPage />} />
            <Route path="organizations" element={<OrganizationsPage />} />
            <Route
              path="organizations/:organizationId/structure"
              element={<OrganizationStructurePage />}
            />
            <Route
              path="organizations/:organizationId/workforce"
              element={<WorkforcePage />}
            />
            <Route
              path="organizations/:organizationId/workforce/agents"
              element={<WorkforceAgentsPage />}
            />
            <Route
              path="organizations/:organizationId/workforce/positions"
              element={<WorkforcePositionsPage />}
            />
            <Route
              path="organizations/:organizationId/governance"
              element={<OrganizationGovernancePage />}
            />
            <Route
              path="organizations/:organizationId/templates"
              element={<OrganizationTemplatesPage />}
            />
            <Route path="settings" element={<SettingsPage />} />
            <Route path="*" element={<NotFoundPage />} />
          </Route>
        </Routes>
      </OrganizationProvider>
    </SessionPermissionsProvider>
  );
}

export default function App() {
  return (
    <ErrorBoundary>
      <AppContent />
    </ErrorBoundary>
  );
}
