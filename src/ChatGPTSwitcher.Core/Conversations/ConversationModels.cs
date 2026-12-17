using ChatGPTSwitcher.Core.Models;

namespace ChatGPTSwitcher.Core.Conversations;

/// <summary>
/// Lightweight conversation summary for listing and search.
/// </summary>
public sealed record ConversationSummary(
    string Id,
    AppKind App,
    string Title,
    string Preview,
    DateTimeOffset TimestampUtc,
    int MessageCount,
    string? WorkspaceOrCwd = null,
    string? AccountHint = null,
    string? SourceLocation = null);

/// <summary>
/// Single conversation message turn.
/// </summary>
public sealed record ConversationTurn(
    string Role,
    string Content,
    DateTimeOffset? TimestampUtc = null);

/// <summary>
/// Full conversation with ordered turns ready for Markdown export.
/// </summary>
public sealed record ConversationDetail(
    ConversationSummary Summary,
    IReadOnlyList<ConversationTurn> Turns);

/// <summary>
/// Source of local conversations for a specific desktop application.
/// </summary>
public interface IConversationSource
{
    AppKind App { get; }

    Task<IReadOnlyList<ConversationSummary>> ListAsync(CancellationToken cancellationToken = default);

    Task<ConversationDetail?> LoadDetailAsync(string conversationId, CancellationToken cancellationToken = default);
}
