using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;
using NetworkProgramming.Data;
using NetworkProgramming.Models;
using NetworkProgramming.Views;

namespace NetworkProgramming.Services;

/// <summary>Logic dùng chung cho conversation 1-1 và gửi tin nhắn.</summary>
public class ChatService(appDbContext db)
{
    public static string DirectKey(ObjectId a, ObjectId b) =>
        string.CompareOrdinal(a.ToString(), b.ToString()) <= 0 ? $"{a}_{b}" : $"{b}_{a}";

    public Task<Conversation?> FindDirectAsync(ObjectId a, ObjectId b)
    {
        var key = DirectKey(a, b);
        return db.Conversations.FirstOrDefaultAsync(c => c.DirectKey == key);
    }

    public async Task<Conversation> GetOrCreateDirectAsync(ObjectId a, ObjectId b)
    {
        var conv = await FindDirectAsync(a, b);
        if (conv is not null) return conv;
        conv = new Conversation { Type = ConversationType.Direct, DirectKey = DirectKey(a, b), CreatedBy = a };
        db.Conversations.Add(conv);
        var members = new[] { new GroupMember { ConversationId = conv.Id, UserId = a }, new GroupMember { ConversationId = conv.Id, UserId = b } };
        db.GroupMembers.AddRange(members);
        try { await SaveAsync(); return conv; }
        catch (Exception e) when (Any(e, IsDuplicateKey))
        {
            // Người kia vừa tạo cùng lúc (unique index DirectKey): bỏ bản của mình, dùng bản đã có.
            foreach (var x in new object[] { conv, members[0], members[1] }) db.Entry(x).State = EntityState.Detached;
            return await FindDirectAsync(a, b) ?? throw new InvalidOperationException("Không tạo được conversation.");
        }
    }

    // Hai thao tác ghi đồng thời trên cùng document làm Mongo báo write conflict (tạm thời): đợi một chút rồi thử lại.
    async Task SaveAsync()
    {
        for (var i = 1; ; i++)
        {
            try { await db.SaveChangesAsync(); return; }
            catch (Exception e) when (i < 5 && Any(e, IsTransient)) { await Task.Delay(40 * i); }
        }
    }

    static bool Any(Exception? e, Func<Exception, bool> test) { for (; e is not null; e = e.InnerException) if (test(e)) return true; return false; }

    static bool IsTransient(Exception e) => e is MongoCommandException c && (c.Code == 112 || c.HasErrorLabel("TransientTransactionError"));

    static bool IsDuplicateKey(Exception e) => e switch
    {
        MongoCommandException c => c.Code == 11000,
        MongoWriteException w => w.WriteError.Category == ServerErrorCategory.DuplicateKey,
        MongoBulkWriteException b => b.WriteErrors.Any(x => x.Category == ServerErrorCategory.DuplicateKey),
        _ => false,
    };

    public const int PageSize = 30;

    /// <summary>Một trang tin nhắn (cũ → mới), gồm các tin gửi trước tin <paramref name="before"/> (id); null = trang mới nhất.</summary>
    public async Task<List<Message>> PageAsync(ObjectId convId, string? before)
    {
        var q = db.Messages.Where(m => m.ConversationId == convId);
        if (ObjectId.TryParse(before, out var bid))
        {
            var pivot = await db.Messages.FirstOrDefaultAsync(m => m.Id == bid && m.ConversationId == convId);
            if (pivot is null) return [];
            var t = pivot.SentAt;
            q = q.Where(m => m.SentAt < t);
        }
        var page = await q.OrderByDescending(m => m.SentAt).Take(PageSize).ToListAsync();
        page.Reverse();
        return page;
    }

    /// <summary>Gửi tin nhắn 1-1. Trả về null nếu không hợp lệ.</summary>
    public async Task<MessageView?> SendDirectAsync(ObjectId from, ObjectId to, string kind, string? text, string? url, string? fileName)
    {
        if (from == to) return null;
        if (kind is not (MessageKind.Text or MessageKind.Image or MessageKind.File)) return null;
        if (kind == MessageKind.Text
                ? string.IsNullOrWhiteSpace(text) || text.Length > 4000
                : string.IsNullOrEmpty(url) || !url.StartsWith("/files/")) return null;

        var ids = new List<ObjectId> { from, to };
        if (await db.Users.CountAsync(u => ids.Contains(u.Id) && u.Status == UserStatus.Active) != 2) return null; // cả hai phải còn hoạt động

        Attachment? att = null;
        if (kind != MessageKind.Text)
        {
            att = await db.Attachments.FirstOrDefaultAsync(a => a.Url == url && a.UploaderId == from && a.MessageId == null);
            if (att is null) return null;
        }

        var conv = await GetOrCreateDirectAsync(from, to);
        var m = new Message { ConversationId = conv.Id, SenderId = from, Kind = kind, Text = kind == MessageKind.Text ? text : null, AttachmentId = att?.Id };
        db.Messages.Add(m);
        if (att is not null) att.MessageId = m.Id;
        conv.LastSenderId = from; conv.LastKind = kind; conv.LastText = m.Text;
        conv.LastFileName = att?.FileName; conv.LastMessageAt = m.SentAt;
        await SaveAsync();
        return MessageView.From(m, att, [], from.ToString(), to.ToString());
    }
        public async Task<(MessageView Message, List<string> Recipients)?> SendGroupAsync(ObjectId from, ObjectId groupId, string kind, string? text, string? url, string? fileName)
        {
            if (kind is not (MessageKind.Text or MessageKind.Image or MessageKind.File)) return null;
            if (kind == MessageKind.Text
                    ? string.IsNullOrWhiteSpace(text) || text.Length > 4000
                    : string.IsNullOrEmpty(url) || !url.StartsWith("/files/")) return null;

            var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == groupId && c.Type == ConversationType.Group);
            if (conv is null) return null;
            var members = await db.GroupMembers.Where(g => g.ConversationId == groupId).ToListAsync();
            if (!members.Any(g => g.UserId == from)) return null;
            var sender = await db.Users.FirstOrDefaultAsync(u => u.Id == from && u.Status == UserStatus.Active);
            if (sender is null) return null;

            Attachment? att = null;
            if (kind != MessageKind.Text)
            {
                att = await db.Attachments.FirstOrDefaultAsync(a => a.Url == url && a.UploaderId == from && a.MessageId == null);
                if (att is null) return null;
            }

            var m = new Message { ConversationId = conv.Id, SenderId = from, Kind = kind, Text = kind == MessageKind.Text ? text : null, AttachmentId = att?.Id };
            db.Messages.Add(m);
            if (att is not null) att.MessageId = m.Id;
            conv.LastSenderId = from; conv.LastKind = kind; conv.LastText = m.Text;
            conv.LastFileName = att?.FileName; conv.LastMessageAt = m.SentAt;
            await SaveAsync();
            return (MessageView.From(m, att, [], from.ToString(), groupId.ToString(), sender.DisplayName),
                    members.Select(g => g.UserId.ToString()).ToList());
        }

        public async Task DeleteConversationsAsync(List<ObjectId> convIds)
        {
            var msgs = await db.Messages.Where(m => convIds.Contains(m.ConversationId)).ToListAsync();
            var msgIds = msgs.Select(m => m.Id).ToList();
            var atts = await db.Attachments.Where(a => a.MessageId != null && msgIds.Contains(a.MessageId.Value)).ToListAsync();
            var reactions = await db.MessageReactions.Where(r => msgIds.Contains(r.MessageId)).ToListAsync();
            var members = await db.GroupMembers.Where(g => convIds.Contains(g.ConversationId)).ToListAsync();
            var convs = await db.Conversations.Where(c => convIds.Contains(c.Id)).ToListAsync();

            foreach (var a in atts) { try { System.IO.File.Delete(UploadStore.PathOf(a.StoredName)); } catch { } }
            db.MessageReactions.RemoveRange(reactions);
            db.Attachments.RemoveRange(atts);
            db.Messages.RemoveRange(msgs);
            db.GroupMembers.RemoveRange(members);
            db.Conversations.RemoveRange(convs);
            await SaveAsync();
        }
    // Lưu trạng thái đã xem trên GroupMember (chat 1-1 và nhóm đều có GroupMember)

    /// <summary>Đánh dấu user đã xem tới tin messageId. Trả về danh sách userId cần báo, null nếu không đổi.</summary>
    public async Task<List<string>?> MarkReadAsync(ObjectId me, ObjectId convId, ObjectId messageId)
    {
        var members = await db.GroupMembers.Where(g => g.ConversationId == convId).ToListAsync();
        var mine = members.FirstOrDefault(g => g.UserId == me);
        if (mine is null) return null; // không phải thành viên

        var msg = await db.Messages.FirstOrDefaultAsync(m => m.Id == messageId && m.ConversationId == convId);
        if (msg is null) return null;
        if (mine.LastReadMessageAt is not null && mine.LastReadMessageAt >= msg.SentAt) return null; // đã xem rồi, không lùi

        mine.LastReadMessageId = msg.Id;
        mine.LastReadMessageAt = msg.SentAt;
        mine.LastReadAt = DateTime.UtcNow;
        await SaveAsync();

        return members.Where(g => g.UserId != me).Select(g => g.UserId.ToString()).ToList();
    }

    /// <summary>Tin cuối cùng mỗi thành viên đã xem (dùng khi mở đoạn chat).</summary>
    public async Task<List<SeenView>> GetReadStateAsync(ObjectId me, ObjectId convId)
    {
        var members = await db.GroupMembers.Where(g => g.ConversationId == convId).ToListAsync();
        if (!members.Any(g => g.UserId == me)) return [];
        return members
            .Where(g => g.LastReadMessageId != null)
            .Select(g => new SeenView(g.UserId.ToString(), g.LastReadMessageId!.Value.ToString(), g.LastReadAt))
            .ToList();
    }

    /// <summary>Số tin chưa đọc của user trong 1 conversation (để làm badge sau này).</summary>
    public async Task<int> CountUnreadAsync(ObjectId me, ObjectId convId)
    {
        var mine = await db.GroupMembers.FirstOrDefaultAsync(g => g.ConversationId == convId && g.UserId == me);
        if (mine is null) return 0;
        var since = mine.LastReadMessageAt ?? DateTime.MinValue;
        return await db.Messages.CountAsync(m => m.ConversationId == convId && m.SenderId != me && m.SentAt > since);
    }
    
}
public record SeenView(string UserId, string MessageId, DateTime? ReadAt);// đánh dấu người dùng đã xem tin nhắn
