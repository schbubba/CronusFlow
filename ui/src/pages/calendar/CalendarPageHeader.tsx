import { PageHeader } from '../../components/shared/PageHeader';

interface CalendarPageHeaderProps {
  canWrite: boolean;
  activeCalendarsCount: number;
  onOpenSharing: () => void;
  onCreate: () => void;
}

export function CalendarPageHeader({
  canWrite,
  activeCalendarsCount,
  onOpenSharing,
  onCreate,
}: CalendarPageHeaderProps) {
  const headerActions = canWrite ? (
    <>
      <button type="button" onClick={onOpenSharing}>
        Sharing &amp; sync
      </button>
      <button
        type="button"
        className="primary"
        disabled={activeCalendarsCount === 0}
        onClick={onCreate}
      >
        New event
      </button>
    </>
  ) : undefined;

  return (
    <PageHeader
      title="Calendar"
      description="See native events and Operations work in one calendar. Changes to operational entries use their owning records."
      actions={headerActions}
    />
  );
}
