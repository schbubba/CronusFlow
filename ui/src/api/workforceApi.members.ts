import { request } from './http';
import { orgPath, query, type FailureFree } from './workforceApi.helpers';
import type {
  MemberContact,
  MemberEngagement,
  WorkforceMember,
} from './workforceApi.types';

export const workforceMembersApi = {
  workforceMembers: (
    organizationId: string,
    includeEnded = false,
  ) =>
    request<FailureFree & { members: WorkforceMember[] }>(
      `${orgPath(organizationId)}/workforce/members${query({ includeEnded })}`,
    ),

  createWorkforceMember: (
    organizationId: string,
    body: {
      givenName: string;
      familyName?: string | null;
      displayName?: string | null;
      primaryEngagementType?: string | null;
      employmentStartDate?: string | null;
      employmentEndDate?: string | null;
    },
  ) =>
    request<WorkforceMember>(
      `${orgPath(organizationId)}/workforce/members`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endWorkforceMember: (
    organizationId: string,
    memberId: string,
    body: { endDate?: string | null; reason?: string | null; expectedRowVersion: number },
  ) =>
    request<WorkforceMember>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  linkWorkforceMemberUser: (
    organizationId: string,
    memberId: string,
    body: { userId: string; expectedRowVersion: number },
  ) =>
    request<WorkforceMember>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/link-user`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  memberEngagements: (organizationId: string, memberId: string) =>
    request<FailureFree & { memberId?: string; engagements: MemberEngagement[] }>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/engagements`,
    ),

  createMemberEngagement: (
    organizationId: string,
    memberId: string,
    body: {
      engagementType: string;
      startDate: string;
      endDate?: string | null;
      jobTitleText?: string | null;
    },
  ) =>
    request<MemberEngagement>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/engagements`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  endMemberEngagement: (
    organizationId: string,
    memberId: string,
    engagementId: string,
    body: { endDate: string; reasonForEnding?: string | null; expectedRowVersion: number },
  ) =>
    request<MemberEngagement>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/engagements/${encodeURIComponent(engagementId)}/end`,
      { method: 'POST', body: JSON.stringify(body) },
    ),

  memberContacts: (organizationId: string, memberId: string) =>
    request<FailureFree & { memberId?: string; contacts: MemberContact[] }>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/contacts`,
    ),

  createMemberContact: (
    organizationId: string,
    memberId: string,
    body: { kind: string; value: string; isPrimary?: boolean },
  ) =>
    request<MemberContact>(
      `${orgPath(organizationId)}/workforce/members/${encodeURIComponent(memberId)}/contacts`,
      { method: 'POST', body: JSON.stringify(body) },
    ),
};
