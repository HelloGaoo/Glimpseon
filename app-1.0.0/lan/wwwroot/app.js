const $ = id => document.getElementById(id);
const q = new URLSearchParams(location.search);
const pinInput = $('pin');
pinInput.value = (q.get('pin') || localStorage.getItem('lan_pin') || '').trim();
if (pinInput.value) localStorage.setItem('lan_pin', pinInput.value);
const getPin = () => pinInput.value.trim();

const conn = $('conn');
let activeTab = 'notify';

function setConn(cls, text) {
  conn.className = 'conn' + (cls ? ' ' + cls : '');
  conn.textContent = text;
}

const toast = $('toast');
let toastTimer;
function showToast(text, ok = true) {
  toast.textContent = text;
  toast.className = 'show ' + (ok ? 'ok' : 'err');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => toast.className = '', 2500);
}

function fmtSize(n) {
  n = Number(n) || 0;
  if (n < 1024) return n + ' B';
  if (n < 1048576) return (n / 1024).toFixed(1).replace(/\.0$/, '') + ' KB';
  if (n < 1073741824) return (n / 1048576).toFixed(1).replace(/\.0$/, '') + ' MB';
  return (n / 1073741824).toFixed(2).replace(/\.00$/, '') + ' GB';
}

function fmtTime(ms) {
  if (!ms) return '';
  const d = new Date(ms);
  const p = n => String(n).padStart(2, '0');
  return p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' + p(d.getHours()) + ':' + p(d.getMinutes());
}

function copyText(text) {
  const fallback = () => {
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    let ok = false;
    try { ok = document.execCommand('copy'); } catch (e) { ok = false; }
    ta.remove();
    showToast(ok ? '已复制' : '复制失败', ok);
  };
  if (navigator.clipboard && window.isSecureContext) {
    navigator.clipboard.writeText(text).then(() => showToast('已复制')).catch(fallback);
  } else {
    fallback();
  }
}

async function api(path, opt = {}) {
  if (!getPin()) {
    setConn('', '待输入访问码');
    const e = new Error('请输入访问码');
    e.code = 401;
    throw e;
  }
  const headers = { ...(opt.headers || {}), 'X-Pin': getPin() };
  let r;
  try {
    r = await fetch(path, { cache: 'no-store', ...opt, headers });
  } catch (err) {
    if (err && err.name === 'AbortError') throw new Error('已取消');
    setConn('err', '未连接');
    throw new Error('无法连接电脑，请确认在同一 Wi-Fi');
  }
  const j = await r.json().catch(() => ({}));
  if (r.status === 401) {
    setConn('err', '访问码错误');
    const e = new Error(j.error || '访问码错误');
    e.code = 401;
    throw e;
  }
  if (!r.ok || !j.ok) {
    const e = new Error(j.error || ('HTTP ' + r.status));
    e.code = r.status;
    e.received = j.received;
    throw e;
  }
  setConn('ok', '已连接');
  return j;
}

// 标签页
const panes = { notify: 'paneNotify', tasks: 'paneTasks', files: 'paneFiles', clip: 'paneClip', device: 'paneDevice' };
function showTab(name) {
  if (!panes[name]) name = 'notify';
  activeTab = name;
  document.querySelectorAll('.tab').forEach(b => b.classList.toggle('active', b.dataset.pane === name));
  Object.entries(panes).forEach(([k, id]) => $(id).classList.toggle('pane-hidden', k !== name));
  if (name === 'tasks') refreshTasks(true);
  else if (name === 'files') refreshFiles();
  else if (name === 'clip') refreshClip();
  else if (name === 'device') refreshDevice();
}
document.querySelectorAll('.tab').forEach(b => b.onclick = () => showTab(b.dataset.pane));

// 通知
const senderInput = $('sender');
senderInput.value = localStorage.getItem('lan_sender') || '';
senderInput.addEventListener('change', () => localStorage.setItem('lan_sender', senderInput.value.trim()));
const typeSeg = $('typeSeg');
const severitySeg = $('severitySeg');
const durationInput = $('duration');
const durationChips = $('durationChips');
const speakToggle = $('speak');
const voiceSel = $('voice');
const voiceRow = $('voiceRow');
const DEFAULTS = { type: 'scroll', duration: '10', severity: 'info', speak: true };
let saved = {};
try { saved = JSON.parse(localStorage.getItem('lan_form') || '{}') || {}; } catch (e) { saved = {}; }
function activeValue(seg, fallback) {
  const b = seg.querySelector('button.active');
  return b ? b.dataset.v : fallback;
}
function setSeg(seg, value) {
  seg.querySelectorAll('button').forEach(b => {
    const on = b.dataset.v === value;
    b.classList.toggle('active', on);
    b.setAttribute('aria-pressed', on);
  });
}
function syncDurationChips() {
  const v = durationInput.value;
  durationChips.querySelectorAll('button').forEach(b => b.classList.toggle('active', b.dataset.v === v));
}
function saveForm() {
  localStorage.setItem('lan_form', JSON.stringify({
    type: activeValue(typeSeg, DEFAULTS.type),
    duration: durationInput.value,
    severity: activeValue(severitySeg, DEFAULTS.severity),
    speak: speakToggle.checked
  }));
}
const validTypes = [...typeSeg.querySelectorAll('button')].map(b => b.dataset.v);
const validSev = [...severitySeg.querySelectorAll('button')].map(b => b.dataset.v);
setSeg(typeSeg, validTypes.includes(saved.type) ? saved.type : DEFAULTS.type);
setSeg(severitySeg, validSev.includes(saved.severity) ? saved.severity : DEFAULTS.severity);
const savedDuration = Number(saved.duration);
durationInput.value = Number.isFinite(savedDuration) && savedDuration >= 1 && savedDuration <= 120 ? String(Math.round(savedDuration)) : DEFAULTS.duration;
speakToggle.checked = typeof saved.speak === 'boolean' ? saved.speak : DEFAULTS.speak;
syncDurationChips();
typeSeg.querySelectorAll('button').forEach(b => b.onclick = () => { setSeg(typeSeg, b.dataset.v); saveForm(); });
severitySeg.querySelectorAll('button').forEach(b => b.onclick = () => { setSeg(severitySeg, b.dataset.v); saveForm(); });
durationChips.querySelectorAll('button').forEach(b => b.onclick = () => { durationInput.value = b.dataset.v; syncDurationChips(); saveForm(); });
durationInput.addEventListener('input', () => { syncDurationChips(); saveForm(); });
speakToggle.addEventListener('change', () => { syncVoiceRow(); saveForm(); });
if (voiceSel.options.length) voiceSel.value = localStorage.getItem('lan_voice') || voiceSel.options[0].value;
if (!voiceSel.value && voiceSel.options.length) voiceSel.value = voiceSel.options[0].value;
voiceSel.addEventListener('change', () => localStorage.setItem('lan_voice', voiceSel.value));
function syncVoiceRow() { voiceRow.hidden = !speakToggle.checked; }
syncVoiceRow();
document.querySelectorAll('.presets button').forEach(b => b.onclick = () => {
  $('title').value = b.dataset.t;
  $('content').value = b.dataset.c;
  document.querySelectorAll('.presets button').forEach(x => x.classList.toggle('active', x === b));
  $('content').focus();
});
$('send').onclick = async () => {
  const content = $('content').value.trim();
  const duration = Math.min(120, Math.max(1, Math.round(Number(durationInput.value) || 10)));
  if (!getPin()) { showToast('请输入访问码', false); return; }
  if (!content) { showToast('请输入内容', false); return; }
  localStorage.setItem('lan_pin', getPin());
  const btn = $('send');
  btn.disabled = true;
  showToast('发送中…');
  try {
    const j = await api('/api/send', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        sender: senderInput.value.trim(),
        title: $('title').value.trim(),
        content,
        type: activeValue(typeSeg, DEFAULTS.type),
        duration,
        severity: activeValue(severitySeg, DEFAULTS.severity),
        speak: speakToggle.checked,
        voice: voiceSel.value
      })
    });
    showToast('已发送', !!j.id);
    document.querySelectorAll('.presets button').forEach(x => x.classList.remove('active'));
  } catch (e) {
    showToast('发送失败：' + e.message, false);
  } finally {
    btn.disabled = false;
  }
};

// 任务
const STATE_LABELS = {
  queued: ['排队中', 'queued'], shown: ['显示中', 'shown'], closed: ['已结束', 'closed'],
  acked: ['已确认', 'acked'], expired: ['已过期', 'expired'], cancelled: ['已取消', 'cancelled'],
  deduped: ['重复已忽略', 'deduped'], throttled: ['发送过频', 'throttled'], failed: ['发送失败', 'failed']
};
const TYPE_LABELS = { corner: '角落', scroll: '滚动', fullscreen: '全屏' };
let tasksBusy = false;
function renderEmpty(text) {
  $('tasks').innerHTML = '';
  const empty = $('taskEmpty');
  empty.hidden = false;
  empty.textContent = text;
  $('sumActive').textContent = '—';
  $('sumNext').textContent = '—';
  $('taskCount').hidden = true;
}
function renderList(j) {
  const active = j.active || [];
  const pending = j.pending || [];
  const rows = [...active, ...pending.map((x, i) => i === 0 ? { ...x, next: true } : x), ...(j.recent || [])];
  const list = $('tasks');
  list.innerHTML = '';
  rows.forEach(item => {
    const st = STATE_LABELS[item.state] || [item.state || '未知', 'closed'];
    const row = document.createElement('div');
    row.className = 'task ' + st[1];
    const top = document.createElement('div');
    top.className = 'task-top';
    const pill = document.createElement('span');
    pill.className = 'pill ' + st[1];
    pill.textContent = st[0];
    top.appendChild(pill);
    if (item.next) {
      const n = document.createElement('span');
      n.className = 'next-tag';
      n.textContent = '下一个';
      top.appendChild(n);
    }
    const typeLabel = document.createElement('span');
    typeLabel.className = 'type';
    typeLabel.textContent = TYPE_LABELS[item.type] || item.type || '';
    top.appendChild(typeLabel);
    const time = document.createElement('time');
    time.textContent = item.at || '';
    top.appendChild(time);
    row.appendChild(top);
    if (item.title) {
      const t = document.createElement('div');
      t.className = 'task-title';
      t.textContent = item.title;
      row.appendChild(t);
    }
    if (item.content) {
      const c = document.createElement('div');
      c.className = 'task-text';
      c.textContent = item.content;
      row.appendChild(c);
    }
    list.appendChild(row);
  });
  const empty = $('taskEmpty');
  if (rows.length === 0) empty.textContent = '暂无记录，发送一条试试';
  empty.hidden = rows.length > 0;
  $('sumActive').textContent = active.length ? (active[0].title || active[0].content || '通知') : '空闲';
  $('sumNext').textContent = pending.length ? (pending[0].title || pending[0].content || '通知') : '无排队';
  const count = active.length + pending.length;
  const badge = $('taskCount');
  badge.hidden = count === 0;
  badge.textContent = count;
}
async function refreshTasks(silent = true) {
  if (!getPin()) {
    setConn('', '待输入访问码');
    renderEmpty('输入访问码后查看任务状态');
    return;
  }
  if (tasksBusy) return;
  tasksBusy = true;
  try {
    const j = await api('/api/queue');
    renderList(j);
  } catch (e) {
    if (e.code === 401) renderEmpty('访问码错误，请重新输入');
    else if (!silent) renderEmpty(e.message);
  } finally {
    tasksBusy = false;
  }
}
$('refresh').onclick = () => refreshTasks(false);

// 文件
const UPLOAD_KEY = 'lan_uploads';
const uploads = [];
let uploadLoopRunning = false;
let filesBusy = false;

function loadUploadMap() {
  try { return JSON.parse(localStorage.getItem(UPLOAD_KEY) || '{}') || {}; } catch (e) { return {}; }
}
function saveUploadMap(map) {
  try { localStorage.setItem(UPLOAD_KEY, JSON.stringify(map)); } catch (e) { /* 忽略 */ }
}
function uploadKey(file, path) { return path + ':' + file.size + ':' + file.lastModified; }

function enqueueFiles(fileList) {
  const arr = [...fileList];
  if (!arr.length) return;
  const map = loadUploadMap();
  arr.forEach(f => {
    const path = (f.webkitRelativePath || '').replace(/^\/+/, '') || f.name;
    const key = uploadKey(f, path);
    uploads.push({ key, file: f, path, size: f.size, sent: 0, status: '等待', uploadId: map[key] || null, controller: null, error: '' });
  });
  renderUploads();
  pumpUploads();
}

async function pumpUploads() {
  if (uploadLoopRunning) return;
  uploadLoopRunning = true;
  try {
    while (true) {
      const next = uploads.find(u => u.status === '等待');
      if (!next) break;
      await runUpload(next);
    }
  } finally {
    uploadLoopRunning = false;
  }
}

async function runUpload(item) {
  item.status = '上传中';
  item.error = '';
  item.controller = new AbortController();
  const signal = item.controller.signal;
  renderUploads();
  try {
    const map = loadUploadMap();
    let uploadId = map[item.key] || item.uploadId || null;
    let received = 0;
    let chunkSize = 4 * 1024 * 1024;
    if (uploadId) {
      try {
        const st = await api('/api/uploads/' + encodeURIComponent(uploadId));
        if (st.size === item.size) {
          received = st.received;
        } else {
          uploadId = null;
        }
      } catch (e) {
        if (e.code === 401) throw e;
        uploadId = null;
      }
    }
    if (!uploadId) {
      const st = await api('/api/uploads/init', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: item.path, size: item.size }),
        signal
      });
      uploadId = st.id;
      received = st.received || 0;
      chunkSize = st.chunkSize || chunkSize;
      map[item.key] = uploadId;
      saveUploadMap(map);
    }
    item.uploadId = uploadId;
    item.sent = received;
    while (received < item.size) {
      if (signal.aborted) throw new DOMException('aborted', 'AbortError');
      const end = Math.min(item.size, received + chunkSize);
      const res = await fetch('/api/uploads/' + encodeURIComponent(uploadId) + '/chunk?offset=' + received, {
        method: 'PUT',
        headers: { 'X-Pin': getPin(), 'Content-Type': 'application/octet-stream' },
        body: item.file.slice(received, end),
        signal,
        cache: 'no-store'
      });
      const j = await res.json().catch(() => ({}));
      if (res.status === 401) {
        setConn('err', '访问码错误');
        throw new Error('访问码错误');
      }
      if (res.status === 409 && typeof j.received === 'number') {
        received = j.received;
        item.sent = received;
        renderUploads();
        continue;
      }
      if (!res.ok || !j.ok) throw new Error(j.error || ('HTTP ' + res.status));
      received = j.received;
      item.sent = received;
      renderUploads();
    }
    const done = await api('/api/uploads/' + encodeURIComponent(uploadId) + '/complete', { method: 'POST', signal });
    const latest = loadUploadMap();
    delete latest[item.key];
    saveUploadMap(latest);
    item.sent = item.size;
    item.status = '已完成';
    item.finalName = done.name;
    renderUploads();
    showToast(done.renamed ? ('已上传，重名保存为 ' + done.name) : ('已上传：' + done.name));
    refreshFiles(true);
  } catch (e) {
    if (e && (e.name === 'AbortError' || e.message === '已取消')) {
      item.status = '已取消';
    } else {
      item.status = '失败';
      item.error = e && e.message ? e.message : '上传失败';
    }
    renderUploads();
  } finally {
    item.controller = null;
  }
}

function renderUploads() {
  const host = $('uploadList');
  host.innerHTML = '';
  uploads.forEach(u => {
    const cls = u.status === '已完成' ? ' done' : (u.status === '失败' || u.status === '已取消' ? ' fail' : '');
    const row = document.createElement('div');
    row.className = 'uItem' + cls;
    const top = document.createElement('div');
    top.className = 'uTop';
    const name = document.createElement('span');
    name.className = 'uName';
    name.textContent = u.path;
    name.title = u.path;
    top.appendChild(name);
    const pct = document.createElement('span');
    pct.className = 'uPct';
    if (u.status === '已完成') pct.textContent = '完成';
    else if (u.status === '失败' || u.status === '已取消') pct.textContent = u.status;
    else if (u.status === '上传中') pct.textContent = Math.floor(u.sent * 100 / Math.max(1, u.size)) + '%';
    else pct.textContent = u.status;
    top.appendChild(pct);
    row.appendChild(top);
    const bar = document.createElement('div');
    bar.className = 'uBar';
    const fill = document.createElement('i');
    fill.style.width = (u.size ? Math.min(100, u.sent * 100 / u.size) : 0) + '%';
    bar.appendChild(fill);
    row.appendChild(bar);
    if (u.error) {
      const err = document.createElement('div');
      err.className = 'sub';
      err.textContent = u.error;
      row.appendChild(err);
    }
    const actions = document.createElement('div');
    actions.className = 'uActions';
    if (u.status === '上传中') {
      const b = document.createElement('button');
      b.className = 'ghost';
      b.type = 'button';
      b.textContent = '取消';
      b.onclick = () => { if (u.controller) u.controller.abort(); };
      actions.appendChild(b);
    } else if (u.status === '失败' || u.status === '已取消') {
      const b = document.createElement('button');
      b.className = 'ghost';
      b.type = 'button';
      b.textContent = '重试';
      b.onclick = () => { u.status = '等待'; u.error = ''; renderUploads(); pumpUploads(); };
      actions.appendChild(b);
    } else if (u.status === '已完成') {
      const b = document.createElement('button');
      b.className = 'ghost';
      b.type = 'button';
      b.textContent = '移除';
      b.onclick = () => { const i = uploads.indexOf(u); if (i >= 0) uploads.splice(i, 1); renderUploads(); };
      actions.appendChild(b);
    }
    if (actions.children.length) row.appendChild(actions);
    host.appendChild(row);
  });
}

function renderInbox(files) {
  const host = $('inboxList');
  host.innerHTML = '';
  if (!files.length) {
    const p = document.createElement('p');
    p.className = 'empty';
    p.textContent = '电脑收件箱为空';
    host.appendChild(p);
    return;
  }
  files.forEach(f => {
    const row = document.createElement('div');
    row.className = 'file-row';
    const name = document.createElement('span');
    name.className = 'file-name';
    name.textContent = f.name;
    name.title = f.name;
    row.appendChild(name);
    const meta = document.createElement('span');
    meta.className = 'file-meta';
    meta.textContent = fmtSize(f.size) + ' · ' + fmtTime(f.mtime);
    row.appendChild(meta);
    const acts = document.createElement('div');
    acts.className = 'file-actions';
    const a = document.createElement('a');
    a.textContent = '下载';
    a.href = '/api/files/download?name=' + encodeURIComponent(f.name) + '&pin=' + encodeURIComponent(getPin());
    a.setAttribute('download', '');
    acts.appendChild(a);
    const del = document.createElement('button');
    del.type = 'button';
    del.textContent = '删除';
    del.onclick = async () => {
      try {
        await api('/api/files?name=' + encodeURIComponent(f.name), { method: 'DELETE' });
        showToast('已删除');
        refreshFiles(true);
      } catch (e) { showToast(e.message, false); }
    };
    acts.appendChild(del);
    row.appendChild(acts);
    host.appendChild(row);
  });
}

function renderShares(shares) {
  const host = $('shareList');
  host.innerHTML = '';
  if (!shares.length) {
    const p = document.createElement('p');
    p.className = 'empty';
    p.textContent = '电脑端可在 设置 → 通知 → 局域网连接 中分享文件或文件夹';
    host.appendChild(p);
    return;
  }
  shares.forEach(s => {
    const row = document.createElement('div');
    row.className = 'file-row';
    const name = document.createElement('span');
    name.className = 'file-name';
    name.textContent = s.isDirectory ? (s.name + '/') : s.name;
    name.title = name.textContent;
    row.appendChild(name);
    const meta = document.createElement('span');
    meta.className = 'file-meta';
    meta.textContent = (s.isDirectory ? '文件夹' : fmtSize(s.size)) + ' · 至 ' + fmtTime(s.expires);
    row.appendChild(meta);
    const acts = document.createElement('div');
    acts.className = 'file-actions';
    const url = location.origin + '/s/' + s.token;
    const a = document.createElement('a');
    a.textContent = '下载';
    a.href = '/s/' + s.token;
    a.target = '_blank';
    a.rel = 'noopener';
    acts.appendChild(a);
    const copy = document.createElement('button');
    copy.type = 'button';
    copy.textContent = '复制链接';
    copy.onclick = () => copyText(url);
    acts.appendChild(copy);
    row.appendChild(acts);
    host.appendChild(row);
  });
}

async function refreshFiles(silent = false) {
  if (!getPin()) {
    renderInbox([]);
    renderShares([]);
    return;
  }
  if (filesBusy) return;
  filesBusy = true;
  try {
    const j = await api('/api/files');
    $('maxFile').textContent = fmtSize(j.maxFileBytes);
    $('retention').textContent = j.retentionDays;
    $('quotaText').textContent = '已用 ' + fmtSize(j.totalBytes) + ' / ' + fmtSize(j.quotaBytes);
    renderInbox(j.files || []);
    renderShares(j.shares || []);
  } catch (e) {
    if (!silent && e.code !== 401) showToast(e.message, false);
    if (e.code === 401) {
      renderInbox([]);
      renderShares([]);
    }
  } finally {
    filesBusy = false;
  }
}

$('filesRefresh').onclick = () => refreshFiles();
$('inboxClear').onclick = async () => {
  if (!getPin()) { showToast('请输入访问码', false); return; }
  if (!confirm('确定清空电脑收件箱？')) return;
  try {
    const j = await api('/api/files?all=1', { method: 'DELETE' });
    showToast('已清空 ' + (j.removed || 0) + ' 个文件');
    refreshFiles(true);
  } catch (e) { showToast(e.message, false); }
};
$('filePick').addEventListener('change', e => { enqueueFiles(e.target.files); e.target.value = ''; });
$('folderPick').addEventListener('change', e => { enqueueFiles(e.target.files); e.target.value = ''; });
const dropZone = $('dropZone');
['dragenter', 'dragover'].forEach(ev => dropZone.addEventListener(ev, e => { e.preventDefault(); dropZone.classList.add('over'); }));
['dragleave', 'drop'].forEach(ev => dropZone.addEventListener(ev, e => { e.preventDefault(); dropZone.classList.remove('over'); }));
dropZone.addEventListener('drop', e => {
  if (e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files.length) enqueueFiles(e.dataTransfer.files);
});

// 文本
async function refreshClip(silent = false) {
  if (!getPin()) return;
  try {
    const j = await api('/api/clipboard');
    const host = $('clipList');
    host.innerHTML = '';
    const items = j.items || [];
    if (!items.length) {
      const p = document.createElement('p');
      p.className = 'empty';
      p.textContent = '暂无文本';
      host.appendChild(p);
      return;
    }
    items.forEach(it => {
      const row = document.createElement('div');
      row.className = 'clip';
      const top = document.createElement('div');
      top.className = 'clip-top';
      const from = document.createElement('span');
      from.className = 'from';
      from.textContent = it.from || '文本';
      top.appendChild(from);
      const time = document.createElement('span');
      time.textContent = fmtTime(it.at);
      top.appendChild(time);
      const copy = document.createElement('button');
      copy.className = 'ghost';
      copy.type = 'button';
      copy.style.marginLeft = 'auto';
      copy.textContent = '复制';
      copy.onclick = () => copyText(it.text);
      top.appendChild(copy);
      row.appendChild(top);
      const pre = document.createElement('div');
      pre.className = 'clip-text';
      pre.textContent = it.text;
      row.appendChild(pre);
      host.appendChild(row);
    });
  } catch (e) {
    if (!silent && e.code !== 401) showToast(e.message, false);
  }
}
$('clipRefresh').onclick = () => refreshClip();
$('clipSend').onclick = async () => {
  const text = $('clipText').value;
  if (!text.trim()) { showToast('请输入文本', false); return; }
  const btn = $('clipSend');
  btn.disabled = true;
  try {
    await api('/api/clipboard', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text }) });
    $('clipText').value = '';
    showToast('已发送到电脑剪贴板');
    refreshClip(true);
  } catch (e) {
    showToast(e.message, false);
  } finally {
    btn.disabled = false;
  }
};
$('clipClear').onclick = async () => {
  if (!getPin()) return;
  try {
    await api('/api/clipboard', { method: 'DELETE' });
    refreshClip(true);
  } catch (e) { showToast(e.message, false); }
};

// 设备
let deviceState = { volume: 0, muted: false };
function applyDevice(j) {
  deviceState = { volume: Number(j.volume) || 0, muted: !!j.muted };
  $('devVolume').value = deviceState.volume;
  $('devVolumeText').textContent = deviceState.volume + '%';
  $('devMuteText').textContent = deviceState.muted ? '已静音' : '正常';
  if (j.host) $('devHost').textContent = '电脑：' + j.host;
}
async function refreshDevice(silent = false) {
  if (!getPin()) return;
  try {
    applyDevice(await api('/api/device'));
  } catch (e) {
    if (!silent && e.code !== 401) showToast(e.message, false);
  }
}
async function deviceAction(action, extra = {}, confirmText = null) {
  if (!getPin()) { showToast('请输入访问码', false); return; }
  if (confirmText && !confirm(confirmText)) return;
  try {
    const j = await api('/api/device/action', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ action, ...extra })
    });
    if (j.wallpaper) showToast('已切换壁纸：' + j.wallpaper);
    else showToast('已发送');
  } catch (e) {
    showToast(e.message, false);
  }
}
$('deviceRefresh').onclick = () => refreshDevice();
$('devVolume').addEventListener('input', () => { $('devVolumeText').textContent = $('devVolume').value + '%'; });
$('devVolume').addEventListener('change', async () => {
  const level = Math.max(0, Math.min(100, Math.round(Number($('devVolume').value) || 0)));
  try {
    applyDevice(await api('/api/device/volume', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ level })
    }));
  } catch (e) { showToast(e.message, false); }
});
$('devMuteBtn').onclick = async () => {
  try {
    const j = await api('/api/device/mute', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ muted: !deviceState.muted })
    });
    applyDevice(j);
    showToast(j.muted ? '已静音' : '已取消静音');
  } catch (e) { showToast(e.message, false); }
};
$('devLockBtn').onclick = () => deviceAction('lock');
$('devScreenBtn').onclick = () => deviceAction('screen-off');
$('devWallBtn').onclick = () => deviceAction('wallpaper-next');
$('devSleepBtn').onclick = () => deviceAction('sleep', { confirm: true }, '确定让电脑进入睡眠？');
$('devRestartBtn').onclick = () => deviceAction('restart', { confirm: true }, '确定重启电脑？');
$('devShutdownBtn').onclick = () => deviceAction('shutdown', { confirm: true }, '确定关闭电脑？');

// 初始化
pinInput.addEventListener('change', () => {
  const value = pinInput.value.trim();
  pinInput.value = value;
  localStorage.setItem('lan_pin', value);
  refreshTasks(false);
  if (activeTab === 'files') refreshFiles();
  else if (activeTab === 'clip') refreshClip();
  else if (activeTab === 'device') refreshDevice();
});
document.addEventListener('visibilitychange', () => { if (!document.hidden) refreshTasks(true); });
setInterval(() => { if (!document.hidden) refreshTasks(true); }, 4000);
refreshTasks(true);
const initialTab = location.hash.replace('#', '');
if (panes[initialTab]) showTab(initialTab);
