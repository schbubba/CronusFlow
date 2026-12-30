import { useState, type FormEvent } from 'react';
import {
  operationsApi,
  type Rule,
  type RuleDraft,
} from '../../api/operationsApi';
import { errorText } from './rulesFailuresDisplay';

type ReportRuleAuthoringSectionProps = {
  onCreated: (rule: Rule) => void;
};

export function ReportRuleAuthoringSection({
  onCreated,
}: ReportRuleAuthoringSectionProps) {
  const [name, setName] = useState('');
  const [automationIdentityId, setAutomationIdentityId] = useState('');
  const [triggerKind, setTriggerKind] = useState<'fixed' | 'interval'>('fixed');
  const [fixedAt, setFixedAt] = useState('');
  const [intervalSeconds, setIntervalSeconds] = useState('3600');
  const [reportKey, setReportKey] = useState('');
  const [definitionVersion, setDefinitionVersion] = useState('1');
  const [templateKey, setTemplateKey] = useState('');
  const [templateVersion, setTemplateVersion] = useState('1');
  const [format, setFormat] = useState('pdf');
  const [projectId, setProjectId] = useState('');
  const [timeZone, setTimeZone] = useState('UTC');
  const [locale, setLocale] = useState('en-US');
  const [parametersText, setParametersText] = useState('{}');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setError(null);
    const definition = Number(definitionVersion);
    const template = Number(templateVersion);
    const interval = Number(intervalSeconds);
    if (!Number.isInteger(definition) || definition <= 0) {
      setError('Definition version must be a positive integer.');
      return;
    }
    if (!Number.isInteger(template) || template <= 0) {
      setError('Template version must be a positive integer.');
      return;
    }
    if (triggerKind === 'interval' && (!Number.isInteger(interval) || interval < 60)) {
      setError('Interval seconds must be a whole number of at least 60.');
      return;
    }
    if (triggerKind === 'fixed' && Number.isNaN(Date.parse(fixedAt))) {
      setError('Fixed at must be an ISO 8601 timestamp.');
      return;
    }

    let inputs: Record<string, unknown>;
    try {
      const parsed: unknown = JSON.parse(parametersText || '{}');
      if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
        throw new Error('Parameters must be a JSON object.');
      }
      inputs = parsed as Record<string, unknown>;
      const entries = Object.entries(inputs);
      if (entries.length > 16) {
        throw new Error('A report rule allows at most 16 parameter entries.');
      }
      for (const [key, value] of entries) {
        if (
          value === null ||
          typeof value === 'object'
        ) {
          throw new Error(
            `Parameter ${key} must be a string, number or boolean scalar.`,
          );
        }
      }
    } catch (cause) {
      setError(errorText(cause, 'Parameters must be a JSON object.'));
      return;
    }

    const fields: Record<string, unknown> = {
      reportKey: reportKey.trim(),
      definitionVersion: definition,
      templateKey: templateKey.trim(),
      templateVersion: template,
      format,
    };
    if (timeZone.trim()) {
      fields.timeZone = timeZone.trim();
    }
    if (locale.trim()) {
      fields.locale = locale.trim();
    }

    const target: Record<string, unknown> = {};
    if (projectId.trim()) {
      target.projectId = projectId.trim();
    }

    const draft: RuleDraft = {
      name: name.trim(),
      trigger:
        triggerKind === 'interval'
          ? { kind: 'time', intervalSeconds: interval }
          : { kind: 'time', fixedAt: new Date(fixedAt).toISOString() },
      conditions: [],
      actions: [
        {
          kind: 'report.generate',
          target,
          fields,
          inputs,
        },
      ],
      automationIdentityId: automationIdentityId.trim(),
    };
    if (!draft.automationIdentityId) {
      setError('Automation identity ID is required.');
      return;
    }
    if (!reportKey.trim() || !templateKey.trim()) {
      setError('Report key and template key are required.');
      return;
    }

    setBusy(true);
    try {
      await operationsApi.validateRuleDraft(draft);
      const created = await operationsApi.createRule(draft);
      onCreated(created);
      setName('');
      setReportKey('');
      setTemplateKey('');
      setParametersText('{}');
    } catch (cause) {
      setError(errorText(cause, 'The report rule could not be validated or created.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="card" aria-labelledby="report-rule-heading">
      <h2 id="report-rule-heading">Author a report rule</h2>
      <p className="muted small">
        report.generate is exclusive in a rule: it submits one queued report
        generation through the existing Operations outbox and reporting worker.
        Rule validation stores your active human reporting authority; no
        automation or agent identity can generate reports. Parameters are
        bounded to 16 scalar literal entries.
      </p>
      {error && (
        <div className="notice notice-error" role="alert">
          <p>{error}</p>
        </div>
      )}
      <form className="operations-form" onSubmit={submit}>
        <label>
          Rule name
          <input
            value={name}
            onChange={(event) => setName(event.target.value)}
            required
          />
        </label>
        <label>
          Automation identity ID
          <input
            value={automationIdentityId}
            onChange={(event) => setAutomationIdentityId(event.target.value)}
            placeholder="svc_automation"
            required
          />
        </label>
        <label>
          Schedule kind
          <select
            value={triggerKind}
            onChange={(event) =>
              setTriggerKind(event.target.value === 'interval' ? 'interval' : 'fixed')
            }
          >
            <option value="fixed">Fixed time</option>
            <option value="interval">Interval</option>
          </select>
        </label>
        {triggerKind === 'fixed' ? (
          <label>
            Fixed at (ISO 8601)
            <input
              value={fixedAt}
              onChange={(event) => setFixedAt(event.target.value)}
              placeholder="2026-12-30T09:00:00Z"
              required
            />
          </label>
        ) : (
          <label>
            Interval seconds (minimum 60)
            <input
              type="number"
              min={60}
              value={intervalSeconds}
              onChange={(event) => setIntervalSeconds(event.target.value)}
              required
            />
          </label>
        )}
        <label>
          Report key
          <input
            value={reportKey}
            onChange={(event) => setReportKey(event.target.value)}
            placeholder="client-status-report"
            required
          />
        </label>
        <label>
          Definition version
          <input
            type="number"
            min={1}
            value={definitionVersion}
            onChange={(event) => setDefinitionVersion(event.target.value)}
            required
          />
        </label>
        <label>
          Template key
          <input
            value={templateKey}
            onChange={(event) => setTemplateKey(event.target.value)}
            placeholder="default-project"
            required
          />
        </label>
        <label>
          Template version
          <input
            type="number"
            min={1}
            value={templateVersion}
            onChange={(event) => setTemplateVersion(event.target.value)}
            required
          />
        </label>
        <label>
          Format
          <select value={format} onChange={(event) => setFormat(event.target.value)}>
            <option value="pdf">pdf</option>
            <option value="docx">docx</option>
            <option value="xlsx">xlsx</option>
          </select>
        </label>
        <label>
          Project ID (optional; omit for organization scope)
          <input
            value={projectId}
            onChange={(event) => setProjectId(event.target.value)}
            placeholder="project_..."
          />
        </label>
        <label>
          Time zone (IANA, optional)
          <input value={timeZone} onChange={(event) => setTimeZone(event.target.value)} />
        </label>
        <label>
          Locale (optional)
          <input value={locale} onChange={(event) => setLocale(event.target.value)} />
        </label>
        <label>
          Parameters (JSON object, max 16 scalar entries)
          <textarea
            value={parametersText}
            onChange={(event) => setParametersText(event.target.value)}
            rows={3}
          />
        </label>
        <div className="actions">
          <button type="submit" disabled={busy}>
            {busy ? 'Validating…' : 'Create report rule'}
          </button>
        </div>
      </form>
    </section>
  );
}
