using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using NetworkProgramming.Data;
using NetworkProgramming.Services;
using NetworkProgramming.Views;

namespace NetworkProgramming.Hubs;

public class ChatHub(appDbContext db, ChatService chat) : Hub
{
    static readonly ConcurrentDictionary<string, int> Conn = new(); // userId -> số tab đang mở
    public static bool IsOnline(string userId) => Conn.ContainsKey(userId);

    string Me => Context.UserIdentifier!;

    public override async Task OnConnectedAsync()
    {
        if (Conn.AddOrUpdate(Me, 1, (_, n) => n + 1) == 1) await Clients.Others.SendAsync("presence", Me, true);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? e)
    {
        var left = Conn.AddOrUpdate(Me, 0, (_, n) => n - 1);
        if (left <= 0)
        {
            Conn.TryRemove(Me, out _);
            var id = ObjectId.Parse(Me);
            var u = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
            if (u is not null) { u.LastSeenAt = DateTime.UtcNow; await db.SaveChangesAsync(); }
            await Clients.Others.SendAsync("presence", Me, false);
        }
        await base.OnDisconnectedAsync(e);
    }

    public async Task Send(string toId, string kind, string? text, string? url, string? fileName)
    {
        if (!ObjectId.TryParse(toId, out var to)) return;
        var m = await chat.SendDirectAsync(ObjectId.Parse(Me), to, kind, text, url, fileName);
        if (m is not null) await Clients.Users(Me, toId).SendAsync("message", m);
    }

    public async Task Typing(string toId)
    {
        if (toId == Me || !ObjectId.TryParse(toId, out _)) return;
        await Clients.User(toId).SendAsync("typing", Me);
    }

    public async Task React(string toId, string messageId, List<ReactionView> reactions)
    {
        if (!ObjectId.TryParse(toId, out _) || !ObjectId.TryParse(messageId, out _)) return;
        await Clients.Users(Me, toId).SendAsync("reaction", messageId, reactions);
    }
        public async Task SendGroup(string groupId, string kind, string? text, string? url, string? fileName)
        {
            if (!ObjectId.TryParse(groupId, out var gid)) return;
            var r = await chat.SendGroupAsync(ObjectId.Parse(Me), gid, kind, text, url, fileName);
            if (r is null) return;
            await Clients.Users(r.Value.Recipients).SendAsync("groupMessage", r.Value.Message);
        }

        public async Task ReactGroup(string groupId, string messageId)
        {
            if (!ObjectId.TryParse(groupId, out var gid) || !ObjectId.TryParse(messageId, out var mid)) return;
            var me = ObjectId.Parse(Me);
            var members = await db.GroupMembers.Where(g => g.ConversationId == gid).ToListAsync();
            if (!members.Any(g => g.UserId == me)) return;
            if (!await db.Messages.AnyAsync(m => m.Id == mid && m.ConversationId == gid)) return;

            var list = (await db.MessageReactions.Where(r => r.MessageId == mid).ToListAsync())
                .Select(r => new ReactionView(r.UserId.ToString(), r.Emoji)).ToList();
            await Clients.Users(members.Select(g => g.UserId.ToString()).ToList()).SendAsync("reaction", messageId, list);
        }
public async Task Seen(string toId, string messageId)
{
    if (toId == Me || !ObjectId.TryParse(toId, out var to) || !ObjectId.TryParse(messageId, out var mid)) return;
    var conv = await chat.FindDirectAsync(ObjectId.Parse(Me), to);
    if (conv is null) return;
    var notify = await chat.MarkReadAsync(ObjectId.Parse(Me), conv.Id, mid);
    if (notify is not null) await Clients.Users(notify).SendAsync("seen", Me, messageId);
}

public async Task SeenGroup(string groupId, string messageId)
{
    if (!ObjectId.TryParse(groupId, out var gid) || !ObjectId.TryParse(messageId, out var mid)) return;
    var notify = await chat.MarkReadAsync(ObjectId.Parse(Me), gid, mid);
    if (notify is not null) await Clients.Users(notify).SendAsync("groupSeen", groupId, Me, messageId);
}
public async Task<List<SeenView>> SeenState(string toId)
{
    if (!ObjectId.TryParse(toId, out var to)) return [];
    var conv = await chat.FindDirectAsync(ObjectId.Parse(Me), to);
    return conv is null ? [] : await chat.GetReadStateAsync(ObjectId.Parse(Me), conv.Id);
}


public async Task<List<SeenView>> SeenStateGroup(string groupId)
{
    if (!ObjectId.TryParse(groupId, out var gid)) return [];
    return await chat.GetReadStateAsync(ObjectId.Parse(Me), gid);
}
}
