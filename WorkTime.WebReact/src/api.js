// API-клиент с JWT-аутентификацией
const API_BASE = import.meta.env.VITE_API_BASE || '';

let token = localStorage.getItem('wt_token') || '';
let currentUser = null;

export function setToken(t) {
  token = t || '';
  if (t) localStorage.setItem('wt_token', t);
  else localStorage.removeItem('wt_token');
}

export function getToken() {
  return token;
}

export function setCurrentUser(u) {
  currentUser = u;
  if (u) localStorage.setItem('wt_user', JSON.stringify(u));
  else localStorage.removeItem('wt_user');
}

export function getCurrentUser() {
  if (currentUser) return currentUser;
  try {
    const raw = localStorage.getItem('wt_user');
    currentUser = raw ? JSON.parse(raw) : null;
  } catch {
    currentUser = null;
  }
  return currentUser;
}

export function isAuthenticated() {
  return !!token;
}

// Подписчики на принудительный выход: при 401 UI должен вернуться на экран входа,
// иначе остаются пустые списки (например, после пересборки контейнера со старым токеном).
let unauthorizedHandlers = [];

export function onUnauthorized(handler) {
  unauthorizedHandlers.push(handler);
  return () => {
    unauthorizedHandlers = unauthorizedHandlers.filter((h) => h !== handler);
  };
}

function notifyUnauthorized() {
  unauthorizedHandlers.slice().forEach((h) => {
    try {
      h();
    } catch { /* ignore */ }
  });
}

async function request(path, options = {}) {
  const headers = { 'Content-Type': 'application/json', ...(options.headers || {}) };
  if (token) headers['Authorization'] = `Bearer ${token}`;

  const resp = await fetch(`${API_BASE}${path}`, { ...options, headers });

  if (resp.status === 401) {
    setToken('');
    setCurrentUser(null);
    notifyUnauthorized();
    throw new Error('Не авторизован');
  }

  if (!resp.ok) {
    let msg = `HTTP ${resp.status}`;
    try {
      const data = await resp.json();
      if (data.message) msg = data.message;
    } catch { /* ignore */ }
    throw new Error(msg);
  }

  if (resp.status === 204) return null;
  return resp.json();
}

// Экспорт отдаёт бинарные файлы (PDF/XLSX), поэтому ответ читается как Blob,
// а не как JSON, и сразу сохраняется на диск.
async function saveDownloadedBlob(blob, name) {
  const postNative = window.WorkTimeNative?.postMessage
    ? message => window.WorkTimeNative.postMessage(message)
    : typeof window.invokeCSharpAction === 'function'
      ? message => window.invokeCSharpAction(message)
      : null;
  if (postNative) {
    const data = await new Promise((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(String(reader.result).split(',')[1]);
      reader.onerror = () => reject(reader.error);
      reader.readAsDataURL(blob);
    });
    postNative(JSON.stringify({ type: 'save-report', name, data }));
    return;
  }
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

async function downloadFile(path, filename) {
  const headers = {};
  if (token) headers['Authorization'] = `Bearer ${token}`;

  const resp = await fetch(`${API_BASE}${path}`, { headers });

  if (resp.status === 401) {
    setToken('');
    setCurrentUser(null);
    notifyUnauthorized();
    throw new Error('Не авторизован');
  }

  if (!resp.ok) {
    let msg = `HTTP ${resp.status}`;
    try {
      const data = await resp.json();
      if (data.message) msg = data.message;
    } catch { /* binary or empty body */ }
    throw new Error(msg);
  }

  await saveDownloadedBlob(await resp.blob(), filename);
}

// POST-экспорт: фильтры (диапазон, пользователи, проекты) передаются телом,
// поэтому GET-версия downloadFile здесь не подходит.
async function downloadFilePost(path, body, filename) {
  const headers = { 'Content-Type': 'application/json' };
  if (token) headers['Authorization'] = `Bearer ${token}`;

  const resp = await fetch(`${API_BASE}${path}`, {
    method: 'POST',
    headers,
    body: JSON.stringify(body)
  });

  if (resp.status === 401) {
    setToken('');
    setCurrentUser(null);
    notifyUnauthorized();
    throw new Error('Не авторизован');
  }

  if (!resp.ok) {
    let msg = `HTTP ${resp.status}`;
    try {
      const data = await resp.json();
      if (data.message) msg = data.message;
    } catch { /* binary or empty body */ }
    throw new Error(msg);
  }

  // Имя файла берём из Content-Disposition, если сервер его вернул.
  let name = filename;
  const cd = resp.headers.get('Content-Disposition') || '';
  const m = cd.match(/filename="?([^"]+)"?/);
  if (m) name = m[1];

  await saveDownloadedBlob(await resp.blob(), name);
}

export const api = {
  // Auth
  login: (email, password) => request('/api/auth/login', {
    method: 'POST',
    body: JSON.stringify({ email, password })
  }),
  register: (email, password, fullName) => request('/api/auth/register', {
    method: 'POST',
    body: JSON.stringify({ email, password, fullName })
  }),

  // WorkEvents
  createEvent: (data) => request('/api/workevents', {
    method: 'POST',
    body: JSON.stringify(data)
  }),
  getEvents: (params = '') => request(`/api/workevents${params}`),
  getEventsSince: (userId, sinceServerOrder) =>
    request(`/api/workevents/events/since?userId=${userId}&sinceServerOrder=${sinceServerOrder || ''}`),
  syncBatch: (events) => request('/api/workevents/batch', {
    method: 'POST',
    body: JSON.stringify(events)
  }),
  // Ручная корректировка события (FR7)
  updateEvent: (id, data) => request(`/api/workevents/${id}`, {
    method: 'PUT',
    body: JSON.stringify(data)
  }),
  deleteEvent: (id) => request(`/api/workevents/${id}`, { method: 'DELETE' }),

  // Sync operations
  postOperations: (ops) => request('/api/sync/operations', {
    method: 'POST',
    body: JSON.stringify(ops)
  }),

  // Users (admin)
  getUsers: () => request('/api/users'),
  createUser: (data) => request('/api/users', { method: 'POST', body: JSON.stringify(data) }),
  updateUser: (id, data) => request(`/api/users/${id}`, { method: 'PUT', body: JSON.stringify(data) }),
  deleteUser: (id) => request(`/api/users/${id}`, { method: 'DELETE' }),
  blockUser: (id) => request(`/api/users/${id}/block`, { method: 'POST' }),
  unblockUser: (id) => request(`/api/users/${id}/unblock`, { method: 'POST' }),

  // Projects
  getProjects: () => request('/api/projects'),
  createProject: (data) => request('/api/projects', { method: 'POST', body: JSON.stringify(data) }),
  updateProject: (id, data) => request(`/api/projects/${id}`, { method: 'PUT', body: JSON.stringify(data) }),
  deleteProject: (id) => request(`/api/projects/${id}`, { method: 'DELETE' }),
  getProjectMembers: (id) => request(`/api/projects/${id}/members`),
  addProjectMember: (id, userId, projectRole = 'Member') =>
    request(`/api/projects/${id}/members`, { method: 'POST', body: JSON.stringify({ userId, projectRole }) }),
  updateProjectMember: (id, userId, projectRole) =>
    request(`/api/projects/${id}/members/${userId}`, { method: 'PUT', body: JSON.stringify({ userId, projectRole }) }),
  removeProjectMember: (id, userId) => request(`/api/projects/${id}/members/${userId}`, { method: 'DELETE' }),

  // Tasks (учёт времени по задачам)
  getMyTasks: (projectId) =>
    request(`/api/tasks/my${projectId ? `?projectId=${projectId}` : ''}`),
  getProjectTasks: (projectId) => request(`/api/tasks/project/${projectId}`),
  getTask: (id) => request(`/api/tasks/${id}`),
  createTask: (data) => request('/api/tasks', { method: 'POST', body: JSON.stringify(data) }),
  updateTask: (id, data) => request(`/api/tasks/${id}`, { method: 'PUT', body: JSON.stringify(data) }),
  deleteTask: (id) => request(`/api/tasks/${id}`, { method: 'DELETE' }),
  // Состав участников задачи: список исполнителей и ответственный.
  updateTaskMembers: (id, memberIds) =>
    request(`/api/tasks/${id}`, { method: 'PUT', body: JSON.stringify({ memberIds }) }),
  getSubtasks: (taskId) => request(`/api/tasks/${taskId}/subtasks`),
  addSubtask: (taskId, data) =>
    request(`/api/tasks/${taskId}/subtasks`, { method: 'POST', body: JSON.stringify(data) }),
  updateSubtask: (taskId, subtaskId, data) =>
    request(`/api/tasks/${taskId}/subtasks/${subtaskId}`, { method: 'PUT', body: JSON.stringify(data) }),
  deleteSubtask: (taskId, subtaskId) =>
    request(`/api/tasks/${taskId}/subtasks/${subtaskId}`, { method: 'DELETE' }),

  // TimeEntries
  getTimeEntries: (params = '') => request(`/api/timeentries${params}`),
  createTimeEntry: (data) => request('/api/timeentries', { method: 'POST', body: JSON.stringify(data) }),
  updateTimeEntry: (id, data) => request(`/api/timeentries/${id}`, { method: 'PUT', body: JSON.stringify(data) }),
  deleteTimeEntry: (id) => request(`/api/timeentries/${id}`, { method: 'DELETE' }),

  // Devices
  getDevices: () => request('/api/devices'),
  registerDevice: (data) => request('/api/devices', { method: 'POST', body: JSON.stringify(data) }),

  // Reports
  getSummary: (userId, from, to) =>
    request(`/api/reports/summary?userId=${userId}&from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`),
  getTeamReport: (from, to) =>
    request(`/api/reports/team?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`),
  getTeamReportByProject: (from, to) =>
    request(`/api/reports/team/by-project?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`),
  getTaskReport: (from, to, projectId) =>
    request(`/api/reports/tasks?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}${projectId ? `&projectId=${projectId}` : ''}`),
  exportPdf: (userId, from, to) =>
    downloadFile(`/api/reports/export/pdf?userId=${userId}&from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`,
      `report_${userId}.pdf`),
  exportXlsx: (userId, from, to) =>
    downloadFile(`/api/reports/export/xlsx?userId=${userId}&from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`,
      `report_${userId}.xlsx`),
  // Расширенный сводный PDF (только Admin): диапазон + выбор пользователей/проектов.
  exportPdfAdmin: ({ from, to, userIds, projectIds }) =>
    downloadFilePost('/api/reports/export/pdf',
      { from, to, userIds: userIds?.length ? userIds : null, projectIds: projectIds?.length ? projectIds : null },
      'team_report.pdf'),

  // Audit logs (admin)
  getAuditLogs: (page = 1, pageSize = 50) =>
    request(`/api/auditlogs?page=${page}&pageSize=${pageSize}`)
};
