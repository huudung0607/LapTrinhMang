const $ = id => document.getElementById(id);
const COLORS = ['#0068ff', '#e8590c', '#2f9e44', '#9c36b5', '#d6336c', '#1098ad', '#f08c00'];
const EMOJIS = ['👍', '❤️', '😂', '😮', '😢', '😡'];
const MIN_MEMBERS = 3;
let me, peer, contacts = [], groups = [], conn, registering = false;
const all = () => [...contacts, ...groups];
const find = id => all().find(x => x.id === id);
const normGroup = g => ({ ...g, isGroup: true, displayName: g.name });

const api = async (url, opts = {}) => {
  const r = await fetch(url, { credentials: 'same-origin', ...opts });
  const body = await r.text();
  if (!r.ok) throw new Error(body.replace(/^"|"$/g, '') || 'Có lỗi xảy ra.');
  try { return JSON.parse(body); } catch { return body; }
};
const post = (url, data) => api(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data) });

// Dùng textContent thay vì innerHTML để nội dung người dùng không chạy được script.
const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
const initial = n => (n.trim()[0] || '?').toUpperCase();
// id là ObjectId (chuỗi) nên băm chuỗi để chọn màu avatar.
const color = id => COLORS[[...String(id)].reduce((h, ch) => (h * 31 + ch.charCodeAt(0)) >>> 0, 0) % COLORS.length];
const hhmm = d => new Date(d + (/Z|\+/.test(d) ? '' : 'Z')).toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' });
const preview = (m, grp) => !m ? '' : (m.mine ? 'Bạn: ' : grp && m.senderName ? m.senderName + ': ' : '') +
    (m.kind === 'image' ? '[Hình ảnh]' : m.kind === 'file' ? '[File] ' + m.fileName : m.text);

function setAvatar(node, name, id, online, isGroup) {
  node.textContent = initial(name);
  node.style.background = color(id);
  node.classList.toggle('on', !!online);
  node.classList.toggle('grp', !!isGroup);
}

function toast(text) {
  const t = el('div', 'toast', text);
  document.body.append(t);
  setTimeout(() => t.remove(), 4500);
}

/* ---------- đăng nhập ---------- */
function setMode(reg) {
  registering = reg;
  $('fName').hidden = !reg; $('fName').required = reg;
  $('authBtn').textContent = reg ? 'Đăng ký' : 'Đăng nhập';
  $('authSub').textContent = reg ? 'Tạo tài khoản mới (cần admin duyệt)' : 'Đăng nhập tài khoản để nhắn tin';
  $('authSwitch').textContent = reg ? 'Đã có tài khoản? Đăng nhập' : 'Chưa có tài khoản? Đăng ký';
  $('authMsg').textContent = '';
}
$('authSwitch').onclick = () => setMode(!registering);
$('authForm').onsubmit = async e => {
  e.preventDefault();
  const msg = $('authMsg'); msg.className = 'auth-msg'; msg.textContent = '';
  try {
    if (registering) {
      const text = await post('/api/register', { username: $('fUser').value, displayName: $('fName').value, password: $('fPass').value });
      setMode(false); msg.className = 'auth-msg ok'; msg.textContent = text;
    } else {
      const u = await post('/api/login', { username: $('fUser').value, password: $('fPass').value });
      if (u.role === 'admin') location.href = '/admin.html'; else start(u);
    }
  } catch (err) { msg.textContent = err.message; }
};

$('logout').onclick = async () => { await api('/api/logout', { method: 'POST' }); location.reload(); };

/* ---------- chat ---------- */
async function start(u) {
  me = u;
  $('auth').hidden = true; $('app').hidden = false;
  setAvatar($('meAvatar'), me.displayName, me.id);
  $('meAvatar').title = me.displayName;

  conn = new signalR.HubConnectionBuilder().withUrl('/chat').withAutomaticReconnect().build();
  conn.on('message', onMessage);
  conn.on('typing', onTyping);
  conn.on('reaction', onReaction);
  conn.on('groupMessage', onGroupMessage);
  conn.on('groupsChanged', loadContacts);
  conn.on('groupRemoved', onGroupRemoved);
  conn.on('seen', onSeen);
  conn.on('groupSeen', onGroupSeen);
  conn.on('presence', (id, online) => {
    const c = contacts.find(x => x.id === id);
    if (c) { c.online = online; if (!online) c.lastSeenAt = new Date().toISOString(); renderContacts(); updateHead(); }
    for (const g of groups) for (const m of g.members) if (m.id === id) m.online = online;
    if (modalGroupId) renderGroupModal();
  });
  conn.onreconnected(loadContacts);
  conn.onclose(() => location.reload()); // phiên hết hạn hoặc bị khóa
  await conn.start();
  await loadContacts();
}

async function loadContacts() {
  const unread = new Set(all().filter(x => x.unread).map(x => x.id));
  const [users, grps] = await Promise.all([api('/api/users'), api('/api/groups')]);
  contacts = users; groups = grps.map(normGroup);
  for (const x of all()) if (unread.has(x.id)) x.unread = true;
  if (peer?.isGroup) { const g = groups.find(x => x.id === peer.id); if (g) peer = g; else closeChat(); }
  renderContacts(); updateHead();
  if (modalGroupId) renderGroupModal();
}

function renderContacts() {
  const q = $('search').value.trim().toLowerCase();
  const ul = $('contacts'); ul.replaceChildren();
  const shown = all().filter(c => c.displayName.toLowerCase().includes(q))
      .sort((a, b) => (b.last?.sentAt || '').localeCompare(a.last?.sentAt || '') || a.displayName.localeCompare(b.displayName));
  if (!shown.length) { ul.append(el('li', 'none', 'Chưa có người dùng nào.')); return; }
  for (const c of shown) {
    const li = el('li', 'contact' + (peer?.id === c.id ? ' sel' : '') + (c.unread ? ' unread' : ''));
    const av = el('div', 'avatar'); setAvatar(av, c.displayName, c.id, c.online, c.isGroup);
    const info = el('div', 'info');
    const row = el('div', 'row');
    row.append(el('span', 'name', c.displayName), el('span', 'time', c.last ? hhmm(c.last.sentAt) : ''));
    info.append(row, el('div', 'prev', c.isGroup && !c.last ? c.members.length + ' thành viên' : preview(c.last, c.isGroup)));
    li.append(av, info);
    li.onclick = () => open(c);
    ul.append(li);
  }
}
$('search').oninput = renderContacts;

function updateHead() {
  if (!peer) return;
  const c = find(peer.id) || peer;
  setAvatar($('peerAvatar'), c.displayName, c.id, c.online, c.isGroup);
  $('peerName').textContent = c.displayName;
  $('groupInfo').hidden = !c.isGroup;
  $('peerStatus').textContent = c.isGroup ? c.members.length + ' thành viên' : c.online ? 'Đang hoạt động' : c.lastSeenAt ? 'Truy cập lúc ' + hhmm(c.lastSeenAt) : 'Ngoại tuyến';
}

async function open(c) {
  peer = c; c.unread = false;
  $('empty').hidden = true; $('pane').hidden = false;
  $('app').classList.add('in-chat');
  updateHead(); renderContacts();
  hasMore = false; oldestId = null;
  $('msgs').replaceChildren(); // xóa ngay để tin realtime đến lúc đang tải không bị ghi đè / lẫn sang chat cũ
  const msgs = await api(historyUrl(c));
  if (peer?.id !== c.id) return; // người dùng đã chuyển/đóng cuộc trò chuyện
  const shown = new Set([...$('msgs').querySelectorAll('[data-mid]')].map(e => e.dataset.mid));
  $('msgs').prepend(...msgs.filter(m => !shown.has(m.id)).map(bubble));
  oldestId = msgs[0]?.id; hasMore = msgs.length === PAGE_SIZE;
  scrollDown(); $('text').focus(); fillScreen();
  await loadSeen(c);
}

/* phân trang: cuộn lên gần đầu thì tải thêm tin cũ */
const PAGE_SIZE = 30; // = ChatService.PageSize
let oldestId = null, hasMore = false, loadingOlder = false;
const historyUrl = (c, before) => (c.isGroup ? `/api/groups/${c.id}/messages` : '/api/messages/' + c.id) + (before ? '?before=' + before : '');
$('msgs').addEventListener('scroll', async () => {
  const box = $('msgs'), c = peer;
  if (box.scrollTop > 40 || !hasMore || loadingOlder || !c) return;
  loadingOlder = true;
  try {
    const older = await api(historyUrl(c, oldestId));
    if (peer?.id !== c.id) return;
    const h = box.scrollHeight;
    box.prepend(...older.map(bubble));renderSeen();
    box.scrollTop += box.scrollHeight - h; // giữ nguyên vị trí đang đọc
    oldestId = older[0]?.id ?? oldestId; hasMore = older.length === PAGE_SIZE;
  } catch (err) { toast(err.message); }
  finally { loadingOlder = false; }
  if (box.scrollHeight <= box.clientHeight) fillScreen();
});
const fillScreen = () => $('msgs').dispatchEvent(new Event('scroll')); // chưa có thanh cuộn thì tự tải tiếp
function closeChat() {seenState = {}; lastSeenSent = null; peer = null; $('app').classList.remove('in-chat'); $('pane').hidden = true; $('empty').hidden = false; renderContacts(); }
$('back').onclick = closeChat;

function bubble(m) {
  const b = el('div', 'm' + (m.fromId === me.id ? ' mine' : ''));
  b.dataset.id = m.id; b.dataset.sender = m.fromId;
  const url = m.url && m.url.startsWith('/files/') ? m.url : null;
  if (m.fromName && m.fromId !== me.id) b.append(el('small', 'sender', m.fromName));
  if (m.kind === 'image' && url) {
    const img = el('img'); img.src = url; img.alt = m.fileName || 'Hình ảnh'; img.loading = 'lazy';
    img.onclick = () => window.open(url, '_blank', 'noopener');
    b.append(img);
  } else if (m.kind === 'file' && url) {
    const a = el('a', 'file'); a.href = url + '?n=' + encodeURIComponent(m.fileName || 'file');
    const t = el('div'); t.append(el('b', '', m.fileName || 'file'), el('small', '', 'Nhấn để tải về'));
    a.append(el('span', 'ico', '📄'), t); b.append(a);
  } else b.append(el('span', '', m.text));

  b.append(el('time', '', hhmm(m.sentAt)));

  const picker = el('div', 'rx-picker');
  for (const emo of EMOJIS) {
    const btn = el('button', 'rx-btn', emo);
    btn.type = 'button';
    btn.onclick = e => { e.stopPropagation(); toggleReaction(m.id, emo); };
    picker.append(btn);
  }
  b.append(picker);

  const bar = el('div', 'rx-bar');
  bar.dataset.mid = m.id;
  renderReactions(bar, m.reactions || []);
  b.append(bar);

  return b;
}

const scrollDown = () => { $('msgs').scrollTop = $('msgs').scrollHeight; };

function onMessage(m) {
  const otherId = m.fromId === me.id ? m.toId : m.fromId;
  const c = contacts.find(x => x.id === otherId);
  if (!c) return loadContacts();
  c.last = { kind: m.kind, text: m.text, fileName: m.fileName, sentAt: m.sentAt, mine: m.fromId === me.id };
  contacts.sort((a, b) => (b.last?.sentAt || '').localeCompare(a.last?.sentAt || ''));
  if (peer?.id === otherId) {
    $('msgs').append(bubble(m)); renderSeen(); markSeen(); scrollDown();
    if (m.fromId !== me.id) { clearTimeout(typingTimer); updateHead(); }
  } else if (m.fromId !== me.id) c.unread = true;
  renderContacts();
}
function onGroupMessage(m) {
  const g = groups.find(x => x.id === m.conversationId);
  if (!g) return loadContacts();
  g.last = { kind: m.kind, text: m.text, fileName: m.fileName, sentAt: m.sentAt, mine: m.fromId === me.id, senderName: m.fromName };
  if (peer?.id === g.id) { $('msgs').append(bubble(m)); renderSeen(); markSeen(); scrollDown(); }
  else if (m.fromId !== me.id) g.unread = true;
  renderContacts();
}

function onGroupRemoved(id, reason) {
  groups = groups.filter(g => g.id !== id);
  if (peer?.id === id) closeChat();
  if (modalGroupId === id) closeModal();
  renderContacts();
  toast(reason);
}
function renderReactions(bar, list) {
  bar.replaceChildren();
  if (!list.length) { bar.hidden = true; return; }
  bar.hidden = false;

  const grouped = new Map();
  for (const r of list) {
    const cur = grouped.get(r.emoji) || { count: 0, mine: false };
    cur.count += 1;
    if (r.userId === me.id) cur.mine = true;
    grouped.set(r.emoji, cur);
  }

  for (const [emoji, info] of grouped) {
    const chip = el('button', 'rx-chip' + (info.mine ? ' mine' : ''));
    chip.type = 'button';
    chip.append(el('span', '', emoji), el('span', 'rx-cnt', String(info.count)));
    chip.onclick = e => { e.stopPropagation(); toggleReaction(bar.dataset.mid, emoji); };
    bar.append(chip);
  }
}

async function toggleReaction(messageId, emoji) {
  if (!peer || !messageId) return;
  try {
    const list = await post(`/api/messages/${messageId}/reactions`, { emoji });
    onReaction(messageId, list);
    if (peer.isGroup) await conn.invoke('ReactGroup', peer.id, messageId).catch(() => {});
    else await conn.invoke('React', peer.id, messageId, list).catch(() => {});
  } catch (err) {
    alert(err.message);
  }
}

function onReaction(messageId, list) {
  const bar = $('msgs').querySelector(`.rx-bar[data-mid="${CSS.escape(messageId)}"]`);
  if (bar) renderReactions(bar, list || []);
}

let typingTimer, lastTypingSent = 0;

function onTyping(fromId) {
  if (peer?.id !== fromId) return;
  $('peerStatus').textContent = 'đang nhập...';
  clearTimeout(typingTimer);
  typingTimer = setTimeout(updateHead, 3000);
}

$('text').addEventListener('input', () => {
  if (!peer || peer.isGroup || Date.now() - lastTypingSent < 2000) return;
  lastTypingSent = Date.now();
  conn.invoke('Typing', peer.id).catch(() => { });
});
const send = (kind, text, url, fileName) => conn.invoke(peer.isGroup ? 'SendGroup' : 'Send', peer.id, kind, text, url, fileName);

$('composer').onsubmit = async e => {
  e.preventDefault();
  const t = $('text').value.trim();
  if (!t || !peer) return;
  $('text').value = '';
  await send('text', t, null, null);
};

async function upload(input) {
  const f = input.files[0]; input.value = '';
  if (!f || !peer) return;
  const fd = new FormData(); fd.append('file', f);
  try {
    const r = await api('/api/upload', { method: 'POST', body: fd });
    await send(r.kind, null, r.url, r.fileName);
  } catch (err) { alert(err.message); }
}
$('imgPick').onchange = e => upload(e.target);
$('filePick').onchange = e => upload(e.target);

/* ---------- trạng thái đã xem ---------- */
let seenState = {};      // userId -> id tin nhắn cuối cùng người đó đã xem (của đoạn chat đang mở)
let lastSeenSent = null; // tránh gửi "đã xem" trùng

async function loadSeen(c) {
    seenState = {}; lastSeenSent = null;
    const list = await conn.invoke(c.isGroup ? 'SeenStateGroup' : 'SeenState', c.id).catch(() => []);
    if (peer?.id !== c.id) return; // đã chuyển sang đoạn chat khác
    for (const s of list) seenState[s.userId] = s.messageId;
    renderSeen(); markSeen();
}

//hiện đã xem ở cuối tin nhắn
function markSeen() {
    if (!peer || document.visibilityState !== 'visible' || !document.hasFocus()) return;
    const others = [...$('msgs').querySelectorAll('.m[data-id]')].filter(b => b.dataset.sender !== me.id);
    if (!others.length) return;
    const lastId = others[others.length - 1].dataset.id;
    if (lastId === lastSeenSent) return;
    lastSeenSent = lastId;
    conn.invoke(peer.isGroup ? 'SeenGroup' : 'Seen', peer.id, lastId).catch(() => { lastSeenSent = null; });
}
document.addEventListener('visibilitychange', markSeen);
window.addEventListener('focus', markSeen);

function onSeen(readerId, messageId) {
    if (peer && !peer.isGroup && peer.id === readerId) { seenState[readerId] = messageId; renderSeen(); }
}
function onGroupSeen(groupId, readerId, messageId) {
    if (peer?.isGroup && peer.id === groupId) { seenState[readerId] = messageId; renderSeen(); }
}

// "Đã gửi / Đã xem" dưới tin cuối của mình; nhóm hiện avatar người đã xem
function renderSeen() {
    const box = $('msgs');
    box.querySelectorAll('.seen-status').forEach(x => x.remove());
    if (!peer) return;
    const bubbles = [...box.querySelectorAll('.m[data-id]')];
    if (!bubbles.length) return;
    const idx = new Map(bubbles.map((b, i) => [b.dataset.id, i]));
    const lastIdx = bubbles.length - 1;
    const lastMine = bubbles[lastIdx].dataset.sender === me.id;
    const readers = Object.entries(seenState).filter(([uid, mid]) => uid !== me.id && idx.has(mid));

    if (!peer.isGroup) {
        if (!lastMine) return;
        const seen = readers.some(([, mid]) => idx.get(mid) >= lastIdx);
        bubbles[lastIdx].after(el('div', 'seen-status', seen ? 'Đã xem' : 'Đã gửi'));
        return;
    }

    // Nhóm: mỗi người hiện avatar nhỏ ở tin cuối cùng họ đã xem
    const g = find(peer.id) || peer;
    const nameOf = uid => g.members?.find(x => x.id === uid)?.displayName || '?';
    const pos = new Map();
    for (const [uid, mid] of readers) pos.set(uid, idx.get(mid));
    bubbles.forEach((b, i) => {
    const s = b.dataset.sender;
    if (s !== me.id && (pos.get(s) ?? -1) < i) pos.set(s, i);
    });

    const at = new Map(); // vị trí tin -> [userId]
    for (const [uid, i] of pos) {
    if (bubbles[i].dataset.sender === uid) continue; // không hiện avatar người gửi dưới tin của chính họ
    if (!at.has(i)) at.set(i, []);
    at.get(i).push(uid);
    }
    if (lastMine && !at.has(lastIdx)) bubbles[lastIdx].after(el('div', 'seen-status', 'Đã gửi'));
    for (const [i, uids] of at) {
        const row = el('div', 'seen-status seen-avatars');
        row.title = 'Đã xem: ' + uids.map(nameOf).join(', ');
        for (const uid of uids) {
            const av = el('div', 'avatar seen-av'); setAvatar(av, nameOf(uid), uid, false);
            row.append(av);
        }
        bubbles[i].after(row);
    }
}

/* ---------- nhóm chat ---------- */
let modalGroupId = null;
const addPicked = new Set();
const modal = $('modal');

function openModal(node) { modal.replaceChildren(node); modal.hidden = false; }
function closeModal() { modal.hidden = true; modal.replaceChildren(); modalGroupId = null; addPicked.clear(); }
modal.addEventListener('mousedown', e => { if (e.target === modal) closeModal(); });
document.addEventListener('keydown', e => { if (e.key === 'Escape' && !modal.hidden) closeModal(); });

function picker(users, picked, onChange) {
  const ul = el('ul', 'pick-list');
  if (!users.length) ul.append(el('li', 'none', 'Không còn ai để chọn.'));
  for (const u of users) {
    const lb = el('label', 'pick-row');
    const cb = el('input'); cb.type = 'checkbox'; cb.checked = picked.has(u.id);
    cb.onchange = () => { cb.checked ? picked.add(u.id) : picked.delete(u.id); onChange(); };
    const av = el('div', 'avatar sm'); setAvatar(av, u.displayName, u.id, false);
    lb.append(cb, av, el('span', '', u.displayName));
    const li = el('li'); li.append(lb); ul.append(li);
  }
  return ul;
}

function button(text, cls, onclick) {
  const b = el('button', cls, text); b.type = 'button'; b.onclick = onclick; return b;
}

function openCreateGroup() {
  modalGroupId = null; addPicked.clear();
  const card = el('div', 'modal-card');
  const name = el('input'); name.placeholder = 'Tên nhóm'; name.maxLength = 100;
  const hint = el('p', 'modal-hint');
  const err = el('p', 'modal-err');
  const create = button('Tạo nhóm', 'btn', async () => {
    err.textContent = '';
    if (!name.value.trim()) { err.textContent = 'Hãy nhập tên nhóm.'; return; }
    if (addPicked.size + 1 < MIN_MEMBERS) { err.textContent = `Nhóm cần ít nhất ${MIN_MEMBERS} thành viên (gồm cả bạn).`; return; }
    create.disabled = true;
    try {
      const g = normGroup(await post('/api/groups', { name: name.value, memberIds: [...addPicked] }));
      groups.push(g); closeModal(); renderContacts(); open(g);
    } catch (e) { err.textContent = e.message; create.disabled = false; }
  });
  const refresh = () => { hint.textContent = `Đã chọn ${addPicked.size} người. Nhóm cần ít nhất ${MIN_MEMBERS} thành viên (gồm cả bạn), nên chọn tối thiểu ${MIN_MEMBERS - 1} người.`; };
  refresh();
  const actions = el('div', 'modal-actions'); actions.append(button('Hủy', 'btn ghost', closeModal), create);
  card.append(el('h3', '', 'Tạo nhóm chat'), name, hint, picker(contacts, addPicked, refresh), err, actions);
  openModal(card); name.focus();
}

function updateGroup(g) {
  g = normGroup(g);
  const old = groups.find(x => x.id === g.id);
  if (old?.unread) g.unread = true;
  groups = old ? groups.map(x => x.id === g.id ? g : x) : [...groups, g];
  if (peer?.id === g.id) peer = g;
  renderContacts(); updateHead(); renderGroupModal();
}

function openGroupInfo() {
  if (!peer?.isGroup) return;
  modalGroupId = peer.id; addPicked.clear();
  renderGroupModal();
}

function renderGroupModal() {
  if (!modalGroupId) return;
  const g = groups.find(x => x.id === modalGroupId);
  if (!g) return closeModal();

  const card = el('div', 'modal-card');
  const err = el('p', 'modal-err');
  const run = async fn => { err.textContent = ''; try { await fn(); } catch (e) { err.textContent = e.message; } };

  const head = el('div', 'modal-head');
  head.append(el('h3', '', g.name), el('small', '', g.members.length + ' thành viên'));

  const ul = el('ul', 'pick-list members');
  for (const m of g.members) {
    const li = el('li', 'pick-row');
    const av = el('div', 'avatar sm'); setAvatar(av, m.displayName, m.id, m.online);
    li.append(av, el('span', 'grow', m.displayName + (m.id === me.id ? ' (Bạn)' : '')));
    if (m.role === 'owner') li.append(el('span', 'badge', 'Chủ nhóm'));
    else if (g.canManage) li.append(button('Xóa', 'mini', () => {
      if (!confirm(`Xóa ${m.displayName} khỏi nhóm?`)) return;
      run(async () => updateGroup(await api(`/api/groups/${g.id}/members/${m.id}`, { method: 'DELETE' })));
    }));
    ul.append(li);
  }
  card.append(head, ul);

  if (g.canManage) {
    const candidates = contacts.filter(c => !g.members.some(m => m.id === c.id));
    for (const id of [...addPicked]) if (!candidates.some(c => c.id === id)) addPicked.delete(id);
    const add = button('Thêm vào nhóm', 'btn', () => run(async () => {
      const ids = [...addPicked]; addPicked.clear();
      updateGroup(await post(`/api/groups/${g.id}/members`, { userIds: ids }));
    }));
    const refresh = () => { add.disabled = !addPicked.size; };
    refresh();
    card.append(el('h4', '', 'Thêm thành viên'), picker(candidates, addPicked, refresh), add);
    card.append(button('Giải tán nhóm', 'btn danger', () => {
      if (!confirm(`Giải tán nhóm "${g.name}"? Toàn bộ tin nhắn sẽ bị xóa và không thể khôi phục.`)) return;
      run(async () => {
        await api(`/api/groups/${g.id}`, { method: 'DELETE' });
        groups = groups.filter(x => x.id !== g.id);
        if (peer?.id === g.id) closeChat();
        closeModal(); renderContacts(); toast(`Đã giải tán nhóm "${g.name}".`);
      });
    }));
  } else {
    card.append(el('p', 'modal-hint', 'Chỉ chủ nhóm mới có thể thêm, xóa thành viên hoặc giải tán nhóm.'));
  }

  const actions = el('div', 'modal-actions'); actions.append(button('Đóng', 'btn ghost', closeModal));
  card.append(err, actions);
  openModal(card);
}

$('newGroup').onclick = openCreateGroup;
$('groupInfo').onclick = openGroupInfo;
/* ---------- khởi động: nếu đã có phiên thì vào thẳng ---------- */
(async () => {
  try {
    const u = await api('/api/me');
    if (u.role === 'admin') location.href = '/admin.html'; else start(u);
  } catch { /* chưa đăng nhập */ }
})();
