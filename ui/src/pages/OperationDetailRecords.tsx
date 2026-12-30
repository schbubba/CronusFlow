import { useEffect, useState, type FormEvent } from 'react';
import {
  operationsApi,
  type DefinitionSummary,
  type OperationRecord,
  type RecordTypeDefinition,
} from '../api/operationsApi';
import { EmptyState, ErrorNotice } from '../components/shared/Feedback';
import { displayValue, fieldEntries, formatDateTime } from '../components/operations/shared';

interface OperationDetailRecordsSectionProps {
  operationId: string;
  records: OperationRecord[];
  initialRecordTypes: DefinitionSummary[];
  canRead: boolean;
  canWrite: boolean;
  onRecordAdded: () => void;
}

export function OperationDetailRecordsSection({
  operationId,
  records,
  initialRecordTypes,
  canRead,
  canWrite,
  onRecordAdded,
}: OperationDetailRecordsSectionProps) {
  const [recordTypes, setRecordTypes] = useState<DefinitionSummary[]>([]);
  const [recordTypeKey, setRecordTypeKey] = useState('engagement_intake');
  const [recordTypeDefinition, setRecordTypeDefinition] =
    useState<RecordTypeDefinition | null>(null);
  const [recordTypeError, setRecordTypeError] = useState<string | null>(null);
  const [recordState, setRecordState] = useState('');
  const [recordValues, setRecordValues] = useState<Record<string, string | boolean>>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  useEffect(() => {
    setRecordTypes(initialRecordTypes);
    if (!initialRecordTypes.some((item) => item.typeKey === recordTypeKey)) {
      setRecordTypeKey(initialRecordTypes[0]?.typeKey ?? '');
    }
  }, [initialRecordTypes, recordTypeKey]);

  useEffect(() => {
    if (!canRead || !recordTypeKey) {
      setRecordTypeDefinition(null);
      return;
    }
    let active = true;
    setRecordTypeError(null);
    operationsApi
      .recordType(recordTypeKey)
      .then((definition) => {
        if (active) {
          setRecordTypeDefinition(definition);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setRecordTypeDefinition(null);
          setRecordTypeError(
            cause instanceof Error ? cause.message : 'Could not load record fields.',
          );
        }
      });
    return () => {
      active = false;
    };
  }, [canRead, recordTypeKey]);

  const submitRecord = async (event: FormEvent) => {
    event.preventDefault();
    setFormError(null);
    const fields = recordTypeDefinition?.schema.fields ?? [];
    const data: Record<string, unknown> = {};
    try {
      for (const field of fields) {
        const raw = recordValues[field.name];
        if (field.type === 'boolean') {
          data[field.name] = raw === true;
          continue;
        }
        const text = typeof raw === 'string' ? raw.trim() : '';
        if (!text) {
          continue;
        }
        if (field.type === 'number' || field.type === 'integer') {
          const value = Number(text);
          if (Number.isNaN(value)) {
            throw new Error(`${field.name} must be a number.`);
          }
          data[field.name] = field.type === 'integer' ? Math.trunc(value) : value;
        } else if (field.type === 'list') {
          data[field.name] = text
            .split(',')
            .map((item) => item.trim())
            .filter(Boolean);
        } else {
          data[field.name] = text;
        }
      }
    } catch (cause) {
      setFormError(cause instanceof Error ? cause.message : 'Invalid record data.');
      return;
    }
    setSubmitting(true);
    try {
      await operationsApi.createOperationRecord(operationId, {
        recordTypeKey: recordTypeKey.trim(),
        state: recordState.trim() || undefined,
        data,
      });
      setRecordValues({});
      onRecordAdded();
    } catch (cause) {
      setFormError(
        cause instanceof Error ? cause.message : 'Could not add record.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <section className="card" aria-labelledby="operation-records-heading">
      <h2 id="operation-records-heading">Records</h2>
      {records.length === 0 ? (
        <EmptyState>No records yet.</EmptyState>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Type</th>
                <th>State</th>
                <th>Data</th>
                <th>Updated</th>
              </tr>
            </thead>
            <tbody>
              {records.map((record) => (
                <tr key={record.recordId}>
                  <td>
                    {record.recordTypeKey} v{record.recordTypeVersion}
                  </td>
                  <td>
                    <span className="badge">{record.state}</span>
                  </td>
                  <td>
                    {fieldEntries(record.data)
                      .map(([key, value]) => `${key}: ${displayValue(value)}`)
                      .join(' · ') || '—'}
                  </td>
                  <td>{formatDateTime(record.updatedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {canWrite ? (
        <form className="operations-form" onSubmit={submitRecord}>
          <h3>Add record</h3>
          <label className="field">
            <span>Record type key</span>
            <select
              value={recordTypeKey}
              onChange={(event) => {
                setRecordTypeKey(event.target.value);
                setRecordValues({});
              }}
              required
            >
              {recordTypes.length === 0 && (
                <option value="">{recordTypeKey || 'No record types'}</option>
              )}
              {recordTypes.map((definition) => (
                <option key={definition.typeKey} value={definition.typeKey}>
                  {definition.typeKey}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>State (optional)</span>
            <input
              value={recordState}
              onChange={(event) => setRecordState(event.target.value)}
            />
          </label>
          {recordTypeError && (
            <ErrorNotice
              message={recordTypeError}
              title="Could not load record fields"
            />
          )}
          {recordTypeDefinition?.schema.fields.map((field) => {
            const id = `record-field-${field.name}`;
            const value = recordValues[field.name];
            if (field.type === 'boolean') {
              return (
                <label className="field checkbox-field" key={field.name}>
                  <input
                    id={id}
                    type="checkbox"
                    checked={value === true}
                    onChange={(event) =>
                      setRecordValues((current) => ({
                        ...current,
                        [field.name]: event.target.checked,
                      }))
                    }
                  />
                  <span>{field.name}</span>
                </label>
              );
            }
            if (field.type === 'enum') {
              return (
                <label className="field" key={field.name}>
                  <span>{field.name}</span>
                  <select
                    value={typeof value === 'string' ? value : ''}
                    required={field.required}
                    onChange={(event) =>
                      setRecordValues((current) => ({
                        ...current,
                        [field.name]: event.target.value,
                      }))
                    }
                  >
                    <option value="">Select…</option>
                    {(field.enumValues ?? []).map((option) => (
                      <option key={option} value={option}>
                        {option}
                      </option>
                    ))}
                  </select>
                </label>
              );
            }
            return (
              <label className="field" key={field.name}>
                <span>{field.name}</span>
                <input
                  value={typeof value === 'string' ? value : ''}
                  type={
                    field.type === 'number' || field.type === 'integer'
                      ? 'number'
                      : 'text'
                  }
                  required={field.required}
                  placeholder={
                    field.type === 'list'
                      ? 'Comma-separated values'
                      : field.type === 'date_time'
                        ? 'ISO 8601 date-time'
                        : undefined
                  }
                  onChange={(event) =>
                    setRecordValues((current) => ({
                      ...current,
                      [field.name]: event.target.value,
                    }))
                  }
                />
              </label>
            );
          })}
          {formError && (
            <ErrorNotice message={formError} title="Could not save" />
          )}
          <div className="actions">
            <button
              className="primary"
              type="submit"
              disabled={submitting || !recordTypeDefinition}
            >
              {submitting ? 'Adding…' : 'Add record'}
            </button>
          </div>
        </form>
      ) : (
        <p className="muted small">
          Adding records needs the operations.write permission.
        </p>
      )}
    </section>
  );
}
