using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed record EmailInboundBindingDto(
    string BindingId,
    string ConnectionId,
    string Name,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    JsonElement Mapping,
    IReadOnlyList<string> SenderAllowlist,
    string SenderAuthPolicy,
    int MaxMessageBytes,
    int MaxMessagesPerPoll,
    int ProcessingIntervalSeconds,
    string Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    EmailInboundCursorDto? Cursor);

internal sealed record EmailInboundCursorDto(
    string BindingId,
    string ConnectionId,
    string MailboxKey,
    int UidValidity,
    int LastUid,
    DateTimeOffset? LastPollAt,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int Version,
    DateTimeOffset UpdatedAt);

internal sealed record EmailInboundBindingListDto(IReadOnlyList<EmailInboundBindingDto> Items);

internal sealed record EmailInboundBindingDetailDto(
    EmailInboundBindingDto Binding,
    EmailInboundCursorDto? Cursor);

internal sealed record EmailInboundReceiptDto(
    string ReceiptId,
    string ConnectionId,
    string BindingId,
    string MailboxKey,
    string ProviderMessageId,
    string? RfcMessageId,
    string PayloadHash,
    string SenderAuthResult,
    string SenderAuthEvidence,
    string Status,
    string? ReasonCode,
    string? TriggerId,
    string? ReviewNote,
    string? ReviewedByUserId,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset ReceivedAt,
    DateTimeOffset ExpiresAt);

internal sealed record EmailInboundReceiptListDto(IReadOnlyList<EmailInboundReceiptDto> Items);

internal sealed record EmailInboundTriggerDto(
    string TriggerId,
    string ReceiptId,
    string BindingId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string Status,
    int Attempts,
    int MaxAttempts,
    string? RunId,
    string? LastErrorCode,
    string? LastError,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt);

internal sealed record EmailInboundTriggerListDto(IReadOnlyList<EmailInboundTriggerDto> Items);

internal sealed record EmailInboundReleaseDto(
    EmailInboundReceiptDto Receipt,
    EmailInboundTriggerDto Trigger);
