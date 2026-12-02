using NetworkProgramming.Models;

namespace NetworkProgramming.Views;

public record LastMessageView(string? Kind, string? Text, string? FileName, DateTime SentAt, bool Mine, string? SenderName = null);

public record ContactView(string Id, string DisplayName, bool Online, DateTime? LastSeenAt, LastMessageView? Last);

public record ReactionView(string UserId, string Emoji);

public record MessageView(
    string Id, string ConversationId, string FromId, string ToId,
    string Kind, string? Text, string? Url, string? FileName, DateTime SentAt,
    List<ReactionView> Reactions, string? FromName = null)
{
    /// <param name="me">người xem</param><param name="other">người còn lại trong cuộc trò chuyện 1-1</param>
        public static MessageView From(Message m, Attachment? att, IEnumerable<MessageReaction> reactions, string me, string other, string? fromName = null)
    {
        var from = m.SenderId.ToString();
        return new(m.Id.ToString(), m.ConversationId.ToString(), from, from == me ? other : me,
            m.Kind, m.Text, att?.Url, att?.FileName, m.SentAt,
            reactions.Select(r => new ReactionView(r.UserId.ToString(), r.Emoji)).ToList(), fromName);
    }
}

public record ReactRequest(string? Emoji);

public record UploadView(string Id, string Kind, string Url, string FileName);

public record GroupMemberView(string Id, string DisplayName, string Role, bool Online);

public record GroupView(string Id, string Name, string OwnerId, bool CanManage, List<GroupMemberView> Members, LastMessageView? Last, DateTime CreatedAt);

public record CreateGroupRequest(string? Name, List<string>? MemberIds);

public record AddMembersRequest(List<string>? UserIds);
