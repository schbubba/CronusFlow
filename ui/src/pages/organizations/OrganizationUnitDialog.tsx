import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import type {
  OrganizationUnit,
  OrganizationUnitArchiveRequest,
  OrganizationUnitCreateRequest,
  OrganizationUnitMoveRequest,
  OrganizationUnitUpdateRequest,
} from '../../api/client';
import { BusyButton } from '../../components/shared/Feedback';
import {
  ORGANIZATION_UNIT_TYPES,
  todayDate,
} from '../../lib/organizationStructure';

export type UnitDialogMode =
  | { kind: 'create'; parentUnitId: string | null }
  | { kind: 'edit'; unit: OrganizationUnit }
  | { kind: 'move'; unit: OrganizationUnit }
  | { kind: 'archive'; unit: OrganizationUnit };

export type UnitDialogPayload =
  | { kind: 'create'; body: OrganizationUnitCreateRequest }
  | { kind: 'edit'; unitId: string; body: OrganizationUnitUpdateRequest }
  | { kind: 'move'; unitId: string; body: OrganizationUnitMoveRequest }
  | { kind: 'archive'; unitId: string; body: OrganizationUnitArchiveRequest };

const cleanOptional = (value: string) => {
  const trimmed = value.trim();
  return trimmed.length > 0 ? trimmed : null;
};

export function OrganizationUnitDialog({
  mode,
  units,
  excludedParentIds,
  busy,
  error,
  onSubmit,
  onCancel,
}: {
  mode: UnitDialogMode;
  units: OrganizationUnit[];
  excludedParentIds: Set<string>;
  busy: boolean;
  error: string | null;
  onSubmit: (payload: UnitDialogPayload) => void;
  onCancel: () => void;
}) {
  const titleId = useId();
  const dialogRef = useRef<HTMLDivElement>(null);
  const onCancelRef = useRef(onCancel);
  const busyRef = useRef(busy);
  onCancelRef.current = onCancel;
  busyRef.current = busy;
  const unit = mode.kind === 'create' ? null : mode.unit;
  const [name, setName] = useState(unit?.name ?? '');
  const [unitType, setUnitType] = useState(
    unit?.unitType ?? 'department',
  );
  const [parentUnitId, setParentUnitId] = useState(
    mode.kind === 'create'
      ? (mode.parentUnitId ?? '')
      : mode.kind === 'move'
        ? (mode.unit.parentUnitId ?? '')
        : '',
  );
  const [code, setCode] = useState(unit?.code ?? '');
  const [description, setDescription] = useState(unit?.description ?? '');
  const [effectiveFrom, setEffectiveFrom] = useState(todayDate());
  const [changeReason, setChangeReason] = useState('');

  const title =
    mode.kind === 'create'
      ? 'Create unit'
      : mode.kind === 'edit'
        ? `Edit unit ${mode.unit.name}`
        : mode.kind === 'move'
          ? `Move unit ${mode.unit.name}`
          : `Archive unit ${mode.unit.name}`;
  const confirmLabel =
    mode.kind === 'create'
      ? 'Create unit'
      : mode.kind === 'edit'
        ? 'Save changes'
        : mode.kind === 'move'
          ? 'Confirm move'
          : 'Archive unit';

  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    const focusable = () =>
      Array.from(
        dialogRef.current?.querySelectorAll<HTMLElement>(
          'button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled])',
        ) ?? [],
      );
    (focusable()[0] ?? dialogRef.current)?.focus();

    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        if (!busyRef.current) {
          event.preventDefault();
          onCancelRef.current();
        }
        return;
      }
      if (event.key !== 'Tab') {
        return;
      }
      const items = focusable();
      if (items.length === 0) {
        event.preventDefault();
        dialogRef.current?.focus();
        return;
      }
      const first = items[0];
      const last = items[items.length - 1];
      if (event.shiftKey && document.activeElement === first) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    };

    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      previous?.focus?.();
    };
  }, []);

  useEffect(() => {
    if (busy) {
      dialogRef.current?.focus();
    }
  }, [busy]);

  const parentOptions = units.filter(
    (item) => item.status === 'active' && !excludedParentIds.has(item.unitId),
  );

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (mode.kind === 'create') {
      onSubmit({
        kind: 'create',
        body: {
          parentUnitId: cleanOptional(parentUnitId),
          unitType,
          name: name.trim(),
          code: cleanOptional(code),
          description: cleanOptional(description),
          effectiveFrom,
          changeReason: cleanOptional(changeReason),
        },
      });
      return;
    }
    if (mode.kind === 'edit') {
      onSubmit({
        kind: 'edit',
        unitId: mode.unit.unitId,
        body: {
          unitType,
          name: name.trim(),
          code: cleanOptional(code),
          description: cleanOptional(description),
          effectiveFrom,
          expectedRowVersion: mode.unit.rowVersion,
          changeReason: cleanOptional(changeReason),
        },
      });
      return;
    }
    if (mode.kind === 'move') {
      onSubmit({
        kind: 'move',
        unitId: mode.unit.unitId,
        body: {
          parentUnitId: cleanOptional(parentUnitId),
          effectiveFrom,
          expectedRowVersion: mode.unit.rowVersion,
          changeReason: cleanOptional(changeReason),
        },
      });
      return;
    }
    onSubmit({
      kind: 'archive',
      unitId: mode.unit.unitId,
      body: {
        effectiveFrom,
        expectedRowVersion: mode.unit.rowVersion,
        changeReason: cleanOptional(changeReason),
      },
    });
  };

  return (
    <div
      className="dialog-backdrop"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget && !busy) {
          onCancel();
        }
      }}
    >
      <div
        className="dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        ref={dialogRef}
      >
        <h2 id={titleId}>{title}</h2>
        <form className="structure-dialog-form" onSubmit={submit}>
          {mode.kind === 'archive' && (
            <p>
              Archiving removes this unit from active structure views. Active
              child units must be moved or archived first, and open positions
              block archival.
            </p>
          )}
          {mode.kind === 'move' && (
            <p>
              Moving a unit also moves all of its descendant units. This is a
              structural change only and grants no permissions.
            </p>
          )}
          {(mode.kind === 'create' || mode.kind === 'edit') && (
            <>
              <label className="field">
                <span>Unit name</span>
                <input
                  required
                  maxLength={200}
                  value={name}
                  disabled={busy}
                  onChange={(event) => setName(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Unit type</span>
                <select
                  value={unitType}
                  disabled={busy}
                  onChange={(event) => setUnitType(event.target.value)}
                >
                  {ORGANIZATION_UNIT_TYPES.map((item) => (
                    <option key={item.value} value={item.value}>
                      {item.label}
                    </option>
                  ))}
                </select>
              </label>
            </>
          )}
          {mode.kind === 'create' && (
            <label className="field">
              <span>Parent unit</span>
              <select
                value={parentUnitId}
                disabled={busy}
                onChange={(event) => setParentUnitId(event.target.value)}
              >
                <option value="">No parent (root unit)</option>
                {parentOptions.map((item) => (
                  <option key={item.unitId} value={item.unitId}>
                    {item.name}
                  </option>
                ))}
              </select>
            </label>
          )}
          {mode.kind === 'move' && (
            <label className="field">
              <span>New parent unit</span>
              <select
                value={parentUnitId}
                disabled={busy}
                onChange={(event) => setParentUnitId(event.target.value)}
              >
                <option value="">No parent (root unit)</option>
                {parentOptions.map((item) => (
                  <option key={item.unitId} value={item.unitId}>
                    {item.name}
                  </option>
                ))}
              </select>
            </label>
          )}
          {(mode.kind === 'create' || mode.kind === 'edit') && (
            <>
              <label className="field">
                <span>Code</span>
                <input
                  maxLength={40}
                  value={code}
                  disabled={busy}
                  onChange={(event) => setCode(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Description</span>
                <textarea
                  rows={2}
                  maxLength={1000}
                  value={description}
                  disabled={busy}
                  onChange={(event) => setDescription(event.target.value)}
                />
              </label>
            </>
          )}
          <label className="field">
            <span>Effective date</span>
            <input
              type="date"
              required
              value={effectiveFrom}
              disabled={busy}
              onChange={(event) => setEffectiveFrom(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Change reason</span>
            <textarea
              rows={2}
              maxLength={500}
              value={changeReason}
              disabled={busy}
              onChange={(event) => setChangeReason(event.target.value)}
            />
          </label>
          {error && (
            <p className="field-error" role="alert">
              {error}
            </p>
          )}
          <div className="actions dialog-actions">
            <button type="button" disabled={busy} onClick={onCancel}>
              Cancel
            </button>
            <BusyButton
              type="submit"
              className={mode.kind === 'archive' ? 'danger' : 'primary'}
              busy={busy}
              busyLabel={
                mode.kind === 'archive' ? 'Archiving…' : 'Saving…'
              }
            >
              {confirmLabel}
            </BusyButton>
          </div>
        </form>
      </div>
    </div>
  );
}
