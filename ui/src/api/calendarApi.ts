import { calendarConnectionsApi } from './calendarApi.connections';
import { calendarEntriesApi } from './calendarApi.entries';
import { calendarFeedsApi } from './calendarApi.feeds';

export * from './calendarApi.types';

export const calendarApi = {
  ...calendarEntriesApi,
  ...calendarFeedsApi,
  ...calendarConnectionsApi,
};
