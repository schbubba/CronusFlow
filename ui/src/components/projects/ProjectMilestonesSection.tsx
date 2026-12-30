import { useEffect, useRef, useState } from 'react';
import {
  api,
  type ProjectMilestone,
  type ProjectMilestoneUpdateRequest,
} from '../../api/client';
import { projectDatedRecordEtag } from '../../api/projectsApi';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../shared/Feedback';

function sorted(records: ProjectMilestone[]) {
  return [...records].sort(
    (left, right) =>
      left.dueDate.localeCompare(right.dueDate) ||
      left.milestoneId.localeCompare(right.milestoneId),
  );
}

function formatTimestamp(value: string | null) {
  if (!value) {
    return null;
  }
  return new Date(value).toLocaleString();
}

export function ProjectMilestonesSection({
  projectId,
  projectStatus,
}: {
  projectId: string;
  projectStatus: string;
}) {
  const { scopes, can } = useSessionPermissions();
  const canEdit = scopes !== null && can('project.update', 'run');
  const canWrite = canEdit && projectStatus === 'active';
  const [milestones, setMilestones] = useState<ProjectMilestone[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [reloadToken, setReloadToken] = useState(0);
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [dueDate, setDueDate] = useState('');
  const [timeZone, setTimeZone] = useState('');
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editTitle, setEditTitle] = useState('');
  const [editDescription, setEditDescription] = useState('');
  const [editDueDate, setEditDueDate] = useState('');
  const [editTimeZone, setEditTimeZone] = useState('');
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setError(null);
    api
      .listProjectMilestones(projectId)
      .then((records) => {
        if (active) {
          setMilestones(sorted(records));
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setError(errorState(cause, () => setReloadToken((value) => value + 1)));
        }
      })
      .finally(() => {
        if (active) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, reloadToken]);

  const create = async () => {
    if (!alive.current || busy) {
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const result = await api.createProjectMilestone(projectId, {
        title,
        description: description.trim() ? description : null,
        dueDate,
        timeZone: timeZone.trim() ? timeZone.trim() : null,
      });
      if (!alive.current) {
        return;
      }
      if (result.record) {
        setMilestones((current) =>
          sorted([
            ...current.filter(
              (item) => item.milestoneId !== result.record!.milestoneId,
            ),
            result.record!,
          ]),
        );
      }
      setTitle('');
      setDescription('');
      setDueDate('');
      setTimeZone('');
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

  const beginEdit = (record: ProjectMilestone) => {
    setEditingId(record.milestoneId);
    setEditTitle(record.title);
    setEditDescription(record.description ?? '');
    setEditDueDate(record.dueDate);
    setEditTimeZone(record.timeZone);
    setConfirmDeleteId(null);
    setError(null);
  };

  const saveEdit = async (record: ProjectMilestone) => {
    if (!alive.current || busy) {
      return;
    }
    const request: ProjectMilestoneUpdateRequest = {
      title: editTitle,
      description: editDescription.trim() ? editDescription : '',
      dueDate: editDueDate,
      timeZone: editTimeZone,
    };
    setBusy(true);
    setError(null);
    try {
      const result = await api.updateProjectMilestone(
        projectId,
        record.milestoneId,
        request,
        projectDatedRecordEtag(record.milestoneId, record.version),
      );
      if (!alive.current) {
        return;
      }
      if (result.record) {
        setMilestones((current) =>
          sorted(
            current.map((item) =>
              item.milestoneId === result.record!.milestoneId
                ? result.record!
                : item,
            ),
          ),
        );
      }
      setEditingId(null);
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

  const changeStatus = async (
    record: ProjectMilestone,
    status: 'completed' | 'cancelled',
  ) => {
    if (!alive.current || busy) {
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const result = await api.updateProjectMilestone(
        projectId,
        record.milestoneId,
        { status },
        projectDatedRecordEtag(record.milestoneId, record.version),
      );
      if (!alive.current) {
        return;
      }
      if (result.record) {
        setMilestones((current) =>
          sorted(
            current.map((item) =>
              item.milestoneId === result.record!.milestoneId
                ? result.record!
                : item,
            ),
          ),
        );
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

  const remove = async (record: ProjectMilestone) => {
    if (!alive.current || busy) {
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await api.deleteProjectMilestone(
        projectId,
        record.milestoneId,
        projectDatedRecordEtag(record.milestoneId, record.version),
      );
      if (!alive.current) {
        return;
      }
      setMilestones((current) =>
        current.filter((item) => item.milestoneId !== record.milestoneId),
      );
      setConfirmDeleteId(null);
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
    <div className="project-milestones" aria-busy={busy}>
      {error !== null && <ErrorNotice error={error} />}
      {loading && milestones.length === 0 && error === null && (
        <LoadingState label="Loading project milestones…" />
      )}
      {canWrite && (
        <form
          className="project-milestone-form"
          onSubmit={(event) => {
            event.preventDefault();
            void create();
          }}
        >
          <h3>Add milestone</h3>
          <label className="field">
            <span>Milestone title</span>
            <input
              required
              maxLength={200}
              value={title}
              onChange={(event) => setTitle(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Milestone description</span>
            <textarea
              rows={2}
              maxLength={1000}
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Milestone due date</span>
            <input
              required
              type="date"
              value={dueDate}
              onChange={(event) => setDueDate(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Milestone time zone</span>
            <input
              maxLength={64}
              placeholder="Organization default"
              value={timeZone}
              onChange={(event) => setTimeZone(event.target.value)}
            />
          </label>
          <BusyButton
            type="submit"
            className="primary"
            busy={busy}
            busyLabel="Adding milestone…"
          >
            Add milestone
          </BusyButton>
        </form>
      )}
      {!loading && milestones.length === 0 && error === null && (
        <EmptyState>No project milestones yet.</EmptyState>
      )}
      {milestones.length > 0 && (
        <ul className="project-milestone-list">
          {milestones.map((record) => {
            const isEditing = editingId === record.milestoneId;
            const isOpen = record.status === 'open';
            return (
              <li key={record.milestoneId} className="project-milestone-item">
                {isEditing ? (
                  <form
                    className="project-milestone-edit"
                    onSubmit={(event) => {
                      event.preventDefault();
                      void saveEdit(record);
                    }}
                  >
                    <label className="field">
                      <span>Edit milestone title</span>
                      <input
                        required
                        maxLength={200}
                        value={editTitle}
                        onChange={(event) => setEditTitle(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Edit milestone description</span>
                      <textarea
                        rows={2}
                        maxLength={1000}
                        value={editDescription}
                        onChange={(event) =>
                          setEditDescription(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Edit milestone due date</span>
                      <input
                        required
                        type="date"
                        value={editDueDate}
                        onChange={(event) => setEditDueDate(event.target.value)}
                      />
                    </label>
                    <label className="field">
                      <span>Edit milestone time zone</span>
                      <input
                        required
                        maxLength={64}
                        value={editTimeZone}
                        onChange={(event) => setEditTimeZone(event.target.value)}
                      />
                    </label>
                    <div className="actions">
                      <BusyButton
                        type="submit"
                        busy={busy}
                        busyLabel="Saving milestone…"
                      >
                        Save milestone
                      </BusyButton>
                      <button
                        type="button"
                        onClick={() => setEditingId(null)}
                        disabled={busy}
                      >
                        Cancel edit
                      </button>
                    </div>
                  </form>
                ) : (
                  <>
                    <div className="project-milestone-head">
                      <strong>{record.title}</strong>{' '}
                      <span className="muted small">
                        {record.status} · Due {record.dueDate} ({record.timeZone})
                      </span>
                    </div>
                    {record.description && (
                      <p className="muted small">{record.description}</p>
                    )}
                    {record.completedAt && (
                      <p className="muted small">
                        Completed {formatTimestamp(record.completedAt)}
                      </p>
                    )}
                    {canWrite && (
                      <div className="actions">
                        {isOpen && (
                          <>
                            <button
                              type="button"
                              onClick={() =>
                                void changeStatus(record, 'completed')
                              }
                              disabled={busy}
                            >
                              Complete milestone
                            </button>
                            <button
                              type="button"
                              onClick={() =>
                                void changeStatus(record, 'cancelled')
                              }
                              disabled={busy}
                            >
                              Cancel milestone
                            </button>
                          </>
                        )}
                        <button
                          type="button"
                          onClick={() => beginEdit(record)}
                          disabled={busy}
                        >
                          Edit milestone
                        </button>
                        {confirmDeleteId === record.milestoneId ? (
                          <>
                            <button
                              type="button"
                              onClick={() => void remove(record)}
                              disabled={busy}
                            >
                              Confirm delete
                            </button>
                            <button
                              type="button"
                              onClick={() => setConfirmDeleteId(null)}
                              disabled={busy}
                            >
                              Keep milestone
                            </button>
                          </>
                        ) : (
                          <button
                            type="button"
                            onClick={() => setConfirmDeleteId(record.milestoneId)}
                            disabled={busy}
                          >
                            Delete milestone
                          </button>
                        )}
                      </div>
                    )}
                  </>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
