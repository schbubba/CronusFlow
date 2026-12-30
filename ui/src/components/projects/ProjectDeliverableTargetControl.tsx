import { useEffect, useRef, useState } from 'react';
import {
  api,
  type ProjectDeliverableTarget,
} from '../../api/client';
import { projectDatedRecordEtag } from '../../api/projectsApi';
import {
  BusyButton,
  ErrorNotice,
  errorState,
  type ErrorState,
} from '../shared/Feedback';

export function TargetControl({
  projectId,
  workflowId,
  workflowVersion,
  outputName,
  target,
  canWrite,
  onSaved,
  onCleared,
}: {
  projectId: string;
  workflowId: string;
  workflowVersion: string;
  outputName: string;
  target: ProjectDeliverableTarget | undefined;
  canWrite: boolean;
  onSaved: (record: ProjectDeliverableTarget) => void;
  onCleared: (targetId: string) => void;
}) {
  const [date, setDate] = useState(target?.targetDate ?? '');
  const [zone, setZone] = useState(target?.timeZone ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  if (!canWrite) {
    return (
      <p className="muted small deliverable-target-readonly">
        {target
          ? `Due ${target.targetDate} (${target.timeZone})`
          : 'No target date.'}
      </p>
    );
  }

  const save = async () => {
    if (!alive.current || busy) {
      return;
    }
    setBusy(true);
    setError(null);
    try {
      if (target) {
        const result = await api.updateProjectDeliverableTarget(
          projectId,
          target.deliverableTargetId,
          {
            targetDate: date,
            timeZone: zone.trim() ? zone.trim() : null,
          },
          projectDatedRecordEtag(target.deliverableTargetId, target.version),
        );
        if (alive.current && result.record) {
          onSaved(result.record);
        }
      } else {
        const result = await api.createProjectDeliverableTarget(projectId, {
          workflowId,
          workflowVersion,
          outputName,
          targetDate: date,
          timeZone: zone.trim() ? zone.trim() : null,
        });
        if (alive.current && result.record) {
          onSaved(result.record);
        }
      }
    } catch (cause) {
      if (alive.current) {
        setError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  const clear = async () => {
    if (!target || !alive.current || busy) {
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await api.deleteProjectDeliverableTarget(
        projectId,
        target.deliverableTargetId,
        projectDatedRecordEtag(target.deliverableTargetId, target.version),
      );
      if (alive.current) {
        onCleared(target.deliverableTargetId);
      }
    } catch (cause) {
      if (alive.current) {
        setError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  return (
    <form
      className="deliverable-target"
      aria-busy={busy}
      onSubmit={(event) => {
        event.preventDefault();
        void save();
      }}
    >
      {error !== null && <ErrorNotice error={error} />}
      <label className="field">
        <span>Target date for {outputName}</span>
        <input
          type="date"
          required
          value={date}
          onChange={(event) => setDate(event.target.value)}
        />
      </label>
      <label className="field">
        <span>Target time zone for {outputName}</span>
        <input
          maxLength={64}
          placeholder={target?.timeZone ?? 'Organization default'}
          value={zone}
          onChange={(event) => setZone(event.target.value)}
        />
      </label>
      <div className="actions">
        <BusyButton
          type="submit"
          busy={busy}
          busyLabel="Saving target…"
        >
          {target ? `Save target for ${outputName}` : `Set target for ${outputName}`}
        </BusyButton>
        {target && (
          <button type="button" onClick={() => void clear()} disabled={busy}>
            Clear target for {outputName}
          </button>
        )}
      </div>
    </form>
  );
}
