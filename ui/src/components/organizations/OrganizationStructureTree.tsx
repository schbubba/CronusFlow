import type { KeyboardEvent } from 'react';
import type { OrganizationUnitTreeNode } from '../../api/client';
import { unitTypeLabel } from '../../lib/organizationStructure';

export function OrganizationStructureTree({
  nodes,
  canManage,
  selectedHistoryUnitId,
  onHistory,
  onCreateChild,
  onEdit,
  onMove,
  onArchive,
}: {
  nodes: OrganizationUnitTreeNode[];
  canManage: boolean;
  selectedHistoryUnitId: string | null;
  onHistory: (unit: OrganizationUnitTreeNode) => void;
  onCreateChild: (unit: OrganizationUnitTreeNode) => void;
  onEdit: (unit: OrganizationUnitTreeNode) => void;
  onMove: (unit: OrganizationUnitTreeNode) => void;
  onArchive: (unit: OrganizationUnitTreeNode) => void;
}) {
  const handleKeyDown = (event: KeyboardEvent<HTMLUListElement>) => {
    if (
      !['ArrowDown', 'ArrowUp', 'ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(
        event.key,
      )
    ) {
      return;
    }
    const current = (event.target as HTMLElement).closest<HTMLElement>(
      '[data-structure-unit]',
    );
    if (!current) {
      return;
    }
    const items = Array.from(
      event.currentTarget.querySelectorAll<HTMLElement>(
        '[data-structure-unit]',
      ),
    );
    const index = items.indexOf(current);
    let target: HTMLElement | undefined;
    if (event.key === 'ArrowDown') {
      target = items[index + 1];
    } else if (event.key === 'ArrowUp') {
      target = items[index - 1];
    } else if (event.key === 'Home') {
      target = items[0];
    } else if (event.key === 'End') {
      target = items[items.length - 1];
    } else if (event.key === 'ArrowRight') {
      target =
        current.querySelector<HTMLElement>(
          ':scope > ul > li[data-structure-unit]',
        ) ?? undefined;
    } else {
      target =
        current.parentElement?.closest<HTMLElement>(
          'li[data-structure-unit]',
        ) ?? undefined;
    }
    if (target) {
      event.preventDefault();
      target.focus();
    }
  };

  return (
    <ul
      className="structure-tree"
      aria-label="Organization units"
      onKeyDown={handleKeyDown}
    >
      {nodes.map((node) => (
        <UnitTreeItem
          key={node.unitId}
          node={node}
          level={1}
          canManage={canManage}
          selectedHistoryUnitId={selectedHistoryUnitId}
          onHistory={onHistory}
          onCreateChild={onCreateChild}
          onEdit={onEdit}
          onMove={onMove}
          onArchive={onArchive}
        />
      ))}
    </ul>
  );
}

function UnitTreeItem({
  node,
  level,
  canManage,
  selectedHistoryUnitId,
  onHistory,
  onCreateChild,
  onEdit,
  onMove,
  onArchive,
}: {
  node: OrganizationUnitTreeNode;
  level: number;
  canManage: boolean;
  selectedHistoryUnitId: string | null;
  onHistory: (unit: OrganizationUnitTreeNode) => void;
  onCreateChild: (unit: OrganizationUnitTreeNode) => void;
  onEdit: (unit: OrganizationUnitTreeNode) => void;
  onMove: (unit: OrganizationUnitTreeNode) => void;
  onArchive: (unit: OrganizationUnitTreeNode) => void;
}) {
  const active = node.status === 'active';
  return (
    <li
      data-structure-unit={node.unitId}
      data-level={level}
      tabIndex={-1}
      aria-current={
        selectedHistoryUnitId === node.unitId ? 'true' : undefined
      }
      className={
        selectedHistoryUnitId === node.unitId
          ? 'structure-tree-item selected'
          : 'structure-tree-item'
      }
    >
      <div className="structure-unit-row">
        <div>
          <strong>{node.name}</strong>
          <p className="muted small">
            {unitTypeLabel(node.unitType)} · {node.status}
            {node.code ? ` · ${node.code}` : ''}
          </p>
          <p className="muted small">
            Effective {node.effectiveFrom}
            {node.effectiveTo ? ` to ${node.effectiveTo}` : ' — open-ended'}
          </p>
          {node.description && <p className="muted small">{node.description}</p>}
        </div>
        <div className="actions structure-unit-actions">
          <button
            type="button"
            aria-label={`View history for ${node.name}`}
            onClick={() => onHistory(node)}
          >
            History
          </button>
          {canManage && active && (
            <>
              <button
                type="button"
                aria-label={`Add child unit to ${node.name}`}
                onClick={() => onCreateChild(node)}
              >
                Add child
              </button>
              <button
                type="button"
                aria-label={`Edit ${node.name}`}
                onClick={() => onEdit(node)}
              >
                Edit
              </button>
              <button
                type="button"
                aria-label={`Move ${node.name}`}
                onClick={() => onMove(node)}
              >
                Move
              </button>
              <button
                type="button"
                aria-label={`Archive ${node.name}`}
                onClick={() => onArchive(node)}
              >
                Archive
              </button>
            </>
          )}
        </div>
      </div>
      {node.children.length > 0 && (
        <ul className="structure-tree-group">
          {node.children.map((child) => (
            <UnitTreeItem
              key={child.unitId}
              node={child}
              level={level + 1}
              canManage={canManage}
              selectedHistoryUnitId={selectedHistoryUnitId}
              onHistory={onHistory}
              onCreateChild={onCreateChild}
              onEdit={onEdit}
              onMove={onMove}
              onArchive={onArchive}
            />
          ))}
        </ul>
      )}
    </li>
  );
}
