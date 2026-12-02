using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using NetworkProgramming.Data;
using NetworkProgramming.Hubs;
using NetworkProgramming.Models;
using NetworkProgramming.Services;
using NetworkProgramming.Views;
using UserModel = NetworkProgramming.Models.User; // tránh nhầm với ControllerBase.User

namespace NetworkProgramming.Controllers;

[ApiController, Authorize, Route("api/groups")]
public class GroupsController(appDbContext db, ChatService chat, IHubContext<ChatHub> hub) : ControllerBase
{
    public const int MinMembers = 3, MaxMembers = 100;
    const string OnlyOwner = "Chỉ chủ nhóm mới có quyền thực hiện thao tác này.";

    [HttpGet]
    public async Task<IEnumerable<GroupView>> Mine()
    {
        var me = User.UserId();
        var myConvIds = (await db.GroupMembers.Where(m => m.UserId == me).ToListAsync()).Select(m => m.ConversationId).ToList();
        var convs = await db.Conversations.Where(c => myConvIds.Contains(c.Id) && c.Type == ConversationType.Group).ToListAsync();
        var convIds = convs.Select(c => c.Id).ToList();
        var members = await db.GroupMembers.Where(m => convIds.Contains(m.ConversationId)).ToListAsync();
        var users = await UsersOf(members.Select(m => m.UserId));
        return convs.Select(c => ToView(c, members.Where(m => m.ConversationId == c.Id), users, me)).ToList();
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateGroupRequest r)
    {
        var me = User.UserId();
        var name = r.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100) return BadRequest("Tên nhóm phải từ 1 đến 100 ký tự.");

        var ids = ParseIds(r.MemberIds)?.Where(i => i != me).Distinct().ToList();
        if (ids is null) return BadRequest("Danh sách thành viên không hợp lệ.");
        if (ids.Count + 1 < MinMembers) return BadRequest($"Nhóm cần ít nhất {MinMembers} thành viên (gồm cả bạn), hãy chọn thêm người.");
        if (ids.Count + 1 > MaxMembers) return BadRequest($"Nhóm tối đa {MaxMembers} thành viên.");
        if (await db.Users.CountAsync(u => ids.Contains(u.Id) && u.Status == UserStatus.Active) != ids.Count)
            return BadRequest("Có thành viên không tồn tại hoặc không còn hoạt động.");

        var conv = new Conversation { Type = ConversationType.Group, Name = name, CreatedBy = me };
        db.Conversations.Add(conv);
        db.GroupMembers.Add(new GroupMember { ConversationId = conv.Id, UserId = me, Role = MemberRole.Owner });
        db.GroupMembers.AddRange(ids.Select(i => new GroupMember { ConversationId = conv.Id, UserId = i, Role = MemberRole.Member }));
        await db.SaveChangesAsync();

        await NotifyChanged(ids.Select(i => i.ToString()));
        return Ok(await BuildAsync(conv, me));
    }

    [HttpPost("{id}/members")]
    public async Task<IActionResult> AddMembers(string id, AddMembersRequest r)
    {
        if (!ObjectId.TryParse(id, out var gid)) return BadRequest();
        var me = User.UserId();
        var (conv, isMember, canManage) = await Access(gid, me);
        if (conv is null || !isMember) return NotFound();
        if (!canManage) return StatusCode(403, OnlyOwner);

        var ids = ParseIds(r.UserIds)?.Distinct().ToList();
        if (ids is null || ids.Count == 0) return BadRequest("Chưa chọn người nào để thêm.");
        var current = (await db.GroupMembers.Where(g => g.ConversationId == gid).ToListAsync()).Select(g => g.UserId).ToHashSet();
        var toAdd = ids.Where(i => !current.Contains(i)).ToList();
        if (toAdd.Count == 0) return BadRequest("Những người này đã ở trong nhóm.");
        if (current.Count + toAdd.Count > MaxMembers) return BadRequest($"Nhóm tối đa {MaxMembers} thành viên.");
        if (await db.Users.CountAsync(u => toAdd.Contains(u.Id) && u.Status == UserStatus.Active) != toAdd.Count)
            return BadRequest("Có thành viên không tồn tại hoặc không còn hoạt động.");

        db.GroupMembers.AddRange(toAdd.Select(i => new GroupMember { ConversationId = gid, UserId = i, Role = MemberRole.Member }));
        await db.SaveChangesAsync();

        await NotifyChanged(current.Concat(toAdd).Where(i => i != me).Select(i => i.ToString()));
        return Ok(await BuildAsync(conv, me));
    }

    [HttpDelete("{id}/members/{userId}")]
    public async Task<IActionResult> RemoveMember(string id, string userId)
    {
        if (!ObjectId.TryParse(id, out var gid) || !ObjectId.TryParse(userId, out var uid)) return BadRequest();
        var me = User.UserId();
        var (conv, isMember, canManage) = await Access(gid, me);
        if (conv is null || !isMember) return NotFound();
        if (!canManage) return StatusCode(403, OnlyOwner);

        var members = await db.GroupMembers.Where(g => g.ConversationId == gid).ToListAsync();
        var target = members.FirstOrDefault(g => g.UserId == uid);
        if (target is null) return NotFound("Người này không ở trong nhóm.");
        if (target.Role == MemberRole.Owner || conv.CreatedBy == uid) return BadRequest("Không thể xóa chủ nhóm. Hãy giải tán nhóm nếu muốn.");
        if (members.Count - 1 < MinMembers) return BadRequest($"Nhóm phải còn ít nhất {MinMembers} thành viên. Hãy thêm người khác trước hoặc giải tán nhóm.");

        db.GroupMembers.Remove(target);
        await db.SaveChangesAsync();

        await hub.Clients.User(uid.ToString()).SendAsync("groupRemoved", gid.ToString(), $"Bạn đã bị xóa khỏi nhóm \"{conv.Name}\".");
        await NotifyChanged(members.Where(g => g.UserId != uid && g.UserId != me).Select(g => g.UserId.ToString()));
        return Ok(await BuildAsync(conv, me));
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Dissolve(string id)
    {
        if (!ObjectId.TryParse(id, out var gid)) return BadRequest();
        var me = User.UserId();
        var (conv, isMember, canManage) = await Access(gid, me);
        if (conv is null || !isMember) return NotFound();
        if (!canManage) return StatusCode(403, OnlyOwner);

        var others = (await db.GroupMembers.Where(g => g.ConversationId == gid && g.UserId != me).ToListAsync())
            .Select(g => g.UserId.ToString()).ToList();
        await chat.DeleteConversationsAsync([gid]);

        if (others.Count > 0)
            await hub.Clients.Users(others).SendAsync("groupRemoved", gid.ToString(), $"Nhóm \"{conv.Name}\" đã bị giải tán.");
        return Ok();
    }

    [HttpGet("{id}/messages")]
    public async Task<IActionResult> History(string id)
    {
        if (!ObjectId.TryParse(id, out var gid)) return BadRequest();
        var me = User.UserId();
        var (conv, isMember, _) = await Access(gid, me);
        if (conv is null || !isMember) return NotFound();

        var msgs = (await db.Messages.Where(m => m.ConversationId == gid)
            .OrderByDescending(m => m.SentAt).Take(200).ToListAsync()).AsEnumerable().Reverse().ToList();
        var msgIds = msgs.Select(m => m.Id).ToList();
        var attIds = msgs.Where(m => m.AttachmentId != null).Select(m => m.AttachmentId!.Value).ToList();
        var atts = (await db.Attachments.Where(a => attIds.Contains(a.Id)).ToListAsync()).ToDictionary(a => a.Id);
        var reactions = (await db.MessageReactions.Where(r => msgIds.Contains(r.MessageId)).ToListAsync()).ToLookup(r => r.MessageId);
        var users = await UsersOf(msgs.Select(m => m.SenderId));

        return Ok(msgs.Select(m => MessageView.From(
            m, m.AttachmentId is { } aid && atts.TryGetValue(aid, out var a) ? a : null,
            reactions[m.Id], me.ToString(), gid.ToString(),
            users.TryGetValue(m.SenderId, out var u) ? u.DisplayName : "Người dùng đã xóa")));
    }

    /* ---------- helpers ---------- */

    // Quyền quản lý = chủ nhóm (Role owner) hoặc người tạo nhóm (CreatedBy)
    async Task<(Conversation? Conv, bool IsMember, bool CanManage)> Access(ObjectId gid, ObjectId me)
    {
        var conv = await db.Conversations.FirstOrDefaultAsync(c => c.Id == gid && c.Type == ConversationType.Group);
        if (conv is null) return (null, false, false);
        var mem = await db.GroupMembers.FirstOrDefaultAsync(g => g.ConversationId == gid && g.UserId == me);
        return (conv, mem is not null, mem is not null && (mem.Role == MemberRole.Owner || conv.CreatedBy == me));
    }

    async Task<Dictionary<ObjectId, UserModel>> UsersOf(IEnumerable<ObjectId> ids)
    {
        var list = ids.Distinct().ToList();
        return (await db.Users.Where(u => list.Contains(u.Id)).ToListAsync()).ToDictionary(u => u.Id);
    }

    async Task<GroupView> BuildAsync(Conversation conv, ObjectId me)
    {
        var members = await db.GroupMembers.Where(g => g.ConversationId == conv.Id).ToListAsync();
        return ToView(conv, members, await UsersOf(members.Select(m => m.UserId)), me);
    }

    static GroupView ToView(Conversation c, IEnumerable<GroupMember> members, Dictionary<ObjectId, UserModel> users, ObjectId me)
    {
        var list = members.ToList();
        var canManage = list.Any(m => m.UserId == me && (m.Role == MemberRole.Owner || c.CreatedBy == me));
        var views = list
            .OrderBy(m => m.Role == MemberRole.Owner ? 0 : 1).ThenBy(m => m.JoinedAt)
            .Select(m => new GroupMemberView(
                m.UserId.ToString(),
                users.TryGetValue(m.UserId, out var u) ? u.DisplayName : "Người dùng đã xóa",
                m.Role, ChatHub.IsOnline(m.UserId.ToString())))
            .ToList();

        LastMessageView? last = null;
        if (c.LastMessageAt is { } at)
        {
            var senderName = c.LastSenderId is { } sid && users.TryGetValue(sid, out var s) ? s.DisplayName : null;
            last = new LastMessageView(c.LastKind, c.LastText, c.LastFileName, at, c.LastSenderId == me, senderName);
        }
        return new GroupView(c.Id.ToString(), c.Name ?? "Nhóm", c.CreatedBy.ToString(), canManage, views, last, c.CreatedAt);
    }

    static List<ObjectId>? ParseIds(List<string>? list)
    {
        var result = new List<ObjectId>();
        foreach (var s in list ?? new List<string>())
        {
            if (!ObjectId.TryParse(s, out var id)) return null;
            result.Add(id);
        }
        return result;
    }

    Task NotifyChanged(IEnumerable<string> userIds) =>
        hub.Clients.Users(userIds.Distinct().ToList()).SendAsync("groupsChanged");
}