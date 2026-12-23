import React, { useState, useEffect, useRef, useCallback, useMemo } from 'react'
import ScrollableTable from './ScrollableTable'
import ResponsiveSelect from './ResponsiveSelect'
import { api, getCurrentUser } from '../api'
import { createUuid, createEvent, getOutbox, syncOutbox, updateOutboxEvent, deleteOutboxEvent } from '../pwaClient'
import { requestBackgroundSync, runSync, SYNCED_EVENT, SYNC_FAILED_EVENT } from '../offlineSync'

// ============================================================
// Вспомогательные функции
// ============================================================

function formatDuration(ms) {
  const totalSec = Math.floor(ms / 1000)
  const h = Math.floor(totalSec / 3600)
  const m = Math.floor((totalSec % 3600) / 60)
  const s = totalSec % 60
  return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
}

function formatDurationShort(minutes) {
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  if (h === 0) return `${m} мин`
  if (m === 0) return `${h} ч`
  return `${h} ч ${m} мин`
}

function formatDateRu(date) {
  return new Date(date).toLocaleDateString('ru-RU', {
    day: 'numeric', month: 'short', year: 'numeric'
  })
}

function formatTimeRu(date) {
  return new Date(date).toLocaleTimeString('ru-RU', {
    hour: '2-digit', minute: '2-digit'
  })
}

// Подписи событий теперь описывают работу над задачей, а не рабочий день.
const TYPE_LABELS = {
  StartWork: 'Старт задачи',
  StartBreak: 'Пауза',
  EndBreak: 'Продолжение',
  EndWork: 'Завершение задачи'
}

const TYPE_ICONS = {
  StartWork: '▶',
  StartBreak: '⏸',
  EndBreak: '▶',
  EndWork: '■'
}

const STATUS_CONFIG = {
  idle:   { text: 'Задача не выбрана', color: '#adb5bd', bg: '#f8f9fa' },
  working:{ text: 'Работаю над задачей', color: '#28a745', bg: '#d4edda' },
  break:  { text: 'Задача на паузе',     color: '#e0a800', bg: '#fff3cd' },
  done:   { text: 'Задача завершена',    color: '#0d6efd', bg: '#d1ecf1' }
}

function lastTaskEvent(events) {
  return events.filter(event => event.taskId)
    .sort((a, b) => new Date(b.timestamp) - new Date(a.timestamp))[0] || null
}

function getStatusKey(allEvents) {
  const last = lastTaskEvent(allEvents || [])
  switch (last?.type) {
    case 'StartWork':
    case 'EndBreak': return 'working'
    case 'StartBreak': return 'break'
    case 'EndWork': return 'done'
    default: return 'idle'
  }
}

function getLastStartWorkEvent(allEvents) {
  const last = lastTaskEvent(allEvents || [])
  return ['StartWork', 'EndBreak'].includes(last?.type) ? last : null
}

function getActiveTaskId(allEvents) {
  const last = lastTaskEvent(allEvents || [])
  return last && last.type !== 'EndWork' ? last.taskId : null
}

function readAccountCache(userId, key, fallback) {
  try { return JSON.parse(localStorage.getItem(`wt_cache:${userId}:${key}`)) ?? fallback }
  catch { return fallback }
}

function writeAccountCache(userId, key, value) {
  try { localStorage.setItem(`wt_cache:${userId}:${key}`, JSON.stringify(value)) }
  catch { /* Storage can be full or disabled. */ }
}

function deviceForUser(userId) {
  const key = `wt_device:${userId}`
  let id = localStorage.getItem(key)
  if (!id) {
    const owner = localStorage.getItem('wt_legacy_device_owner')
    const legacy = localStorage.getItem('deviceId')
    id = legacy && (!owner || owner === userId) ? legacy : createUuid()
    if (legacy && !owner) localStorage.setItem('wt_legacy_device_owner', userId)
    localStorage.setItem(key, id)
  }
  return id
}

function getPeriodRange(period) {
  const to = new Date()
  const from = new Date(to)
  if (period === 'day') from.setDate(from.getDate() - 1)
  else if (period === 'week') from.setDate(from.getDate() - 7)
  else from.setMonth(from.getMonth() - 1)
  return { from, to }
}

// ============================================================
// Модальное окно
// ============================================================

function Modal({ isOpen, onClose, title, children }) {
  if (!isOpen) return null
  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="modal" onClick={e => e.stopPropagation()}>
        <h3>{title}</h3>
        {children}
        <div className="modal-actions">
          <button className="btn btn-small" onClick={onClose}>Отмена</button>
        </div>
      </div>
    </div>
  )
}

// ============================================================
// Основной компонент Dashboard
// ============================================================

export default function Dashboard({ onLogout }) {
  const user = getCurrentUser()
  const [outbox, setOutbox] = useState([])
  const [events, setEvents] = useState(() => readAccountCache(user.id, 'events', []))
  const [summary, setSummary] = useState(() => readAccountCache(user.id, 'summary', null))
  const [projects, setProjects] = useState(() => readAccountCache(user.id, 'projects', []))
  const [tasks, setTasks] = useState(() => readAccountCache(user.id, 'tasks', []))
  const [loading, setLoading] = useState(false)
  const [syncing, setSyncing] = useState(false)
  const [elapsed, setElapsed] = useState(0)
  const [period, setPeriod] = useState('week')
  const [selectedProjectId, setSelectedProjectId] = useState('')
  const [selectedTaskId, setSelectedTaskId] = useState('')
  const [editEvent, setEditEvent] = useState(null)
  const [deleteConfirm, setDeleteConfirm] = useState(null)
  const [error, setError] = useState('')
  const [syncMessage, setSyncMessage] = useState('')
  const [clearOutboxConfirm, setClearOutboxConfirm] = useState(false)
  const [subtaskTask, setSubtaskTask] = useState(null)
  const [subtasks, setSubtasks] = useState([])
  const [subtaskForm, setSubtaskForm] = useState({ title: '', description: '', minutesSpent: 30 })
  const [deviceId] = useState(() => deviceForUser(user.id))
  const elapsedRef = useRef(null)

  // ---------- Загрузка данных ----------

  useEffect(() => {
    ensureDeviceRegistered(deviceId)
    loadProjects()
    loadTasks()
    loadOutbox()
    loadEvents()
    loadSummary()
    runSync('mount')
    const refreshTimer = setInterval(() => {
      loadEvents()
      loadTasks()
      loadProjects()
    }, 30000)
    return () => clearInterval(refreshTimer)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  useEffect(() => {
    const onSynced = () => {
      loadOutbox()
      loadEvents()
      loadSummary()
      loadTasks()
    }

    const onSyncFailed = () => {
      loadOutbox()
    }

    window.addEventListener(SYNCED_EVENT, onSynced)
    window.addEventListener(SYNC_FAILED_EVENT, onSyncFailed)

    return () => {
      window.removeEventListener(SYNCED_EVENT, onSynced)
      window.removeEventListener(SYNC_FAILED_EVENT, onSyncFailed)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // ---------- Производные данные ----------

  const allEvents = useMemo(() => {
    const merged = new Map()

    for (const o of outbox) {
      merged.set(o.Id, {
        id: o.Id,
        type: o.Type,
        timestamp: o.Timestamp,
        projectId: o.ProjectId ?? null,
        taskId: o.TaskId ?? null,
        serverOrder: null,
        pending: true
      })
    }

    for (const e of events) {
      merged.set(e.id, { ...e, pending: false })
    }

    return [...merged.values()]
  }, [outbox, events])

  const statusKey = useMemo(() => getStatusKey(allEvents), [allEvents])
  const statusConfig = STATUS_CONFIG[statusKey]
  const activeTaskId = useMemo(() => getActiveTaskId(allEvents), [allEvents])

  const projectTasks = useMemo(() => {
    if (!selectedProjectId) return tasks
    return tasks.filter(t => t.projectId === selectedProjectId)
  }, [tasks, selectedProjectId])

  const selectedTask = useMemo(
    () => tasks.find(t => t.id === selectedTaskId) || null,
    [tasks, selectedTaskId]
  )

  const activeTask = useMemo(
    () => tasks.find(t => t.id === activeTaskId) || null,
    [tasks, activeTaskId]
  )

  useEffect(() => {
    if (!activeTask) return
    setSelectedProjectId(activeTask.projectId || "")
    setSelectedTaskId(activeTask.id)
  }, [activeTaskId, activeTask?.projectId])

  const filteredEvents = useMemo(() => {
    const { from } = getPeriodRange(period)

    return allEvents
      .filter(e => new Date(e.timestamp) >= from)
      .sort((a, b) => new Date(b.timestamp) - new Date(a.timestamp))
  }, [allEvents, period])

  // ---------- Живой таймер ----------

  useEffect(() => {
    if (statusKey !== 'working') {
      setElapsed(0)
      return
    }
    const lastStart = getLastStartWorkEvent(allEvents)
    if (!lastStart) { setElapsed(0); return }

    const startedAt = new Date(lastStart.timestamp).getTime()
    setElapsed(Date.now() - startedAt)

    if (elapsedRef.current) clearInterval(elapsedRef.current)
    elapsedRef.current = setInterval(() => {
      setElapsed(Date.now() - startedAt)
    }, 1000)

    return () => { if (elapsedRef.current) clearInterval(elapsedRef.current) }
  }, [statusKey, allEvents])

  // ---------- Device ----------

  async function ensureDeviceRegistered(id) {
    if (!id || !user?.id) return
    try {
      await api.registerDevice({ id, userId: user.id, name: window.WorkTimeNative ? 'WorkTime Mobile' : typeof window.invokeCSharpAction === 'function' ? 'WorkTime Desktop' : 'Web PWA', platform: navigator.platform || 'Web' })
    } catch { /* silently fail, will retry on sync */ }
  }

  // ---------- Загрузка ----------

  async function loadProjects() {
    try {
      const data = await api.getProjects() || []
      setProjects(data)
      writeAccountCache(user.id, 'projects', data)
    } catch { /* Сохраняем доступные ранее проекты офлайн. */ }
  }

  async function loadTasks() {
    try {
      const data = await api.getMyTasks()
      setTasks(data || [])
      writeAccountCache(user.id, 'tasks', data || [])
    } catch { /* задачи могут быть недоступны офлайн */ }
  }

  async function loadOutbox() {
    try { setOutbox(await getOutbox()) } catch { /* ignore */ }
  }

  async function loadEvents() {
    try {
      const data = await api.getEvents(`?userId=${encodeURIComponent(user.id)}`)
      setEvents((data || []).filter(event => event.userId === user.id))
      writeAccountCache(user.id, 'events', (data || []).filter(event => event.userId === user.id))
    } catch (e) { setError('Ошибка загрузки событий: ' + e.message) }
  }

  async function loadSummary() {
    try {
      const now = new Date()
      const from = new Date(now)
      from.setDate(from.getDate() - 7)
      const s = await api.getSummary(user.id, from.toISOString(), now.toISOString())
      setSummary(s)
      writeAccountCache(user.id, 'summary', s)
    } catch { /* ignore */ }
  }

  // ---------- Действия по задаче ----------

  const handleAction = useCallback(async (type) => {
    if (!user?.id || !deviceId) { setError('Не хватает данных пользователя'); return }

    const taskForAction = type === 'StartWork'
      ? selectedTask
      : activeTask

    if (!taskForAction || !taskForAction.canTrack) {
      setError('Сначала выберите задачу проекта')
      return
    }

    setLoading(true)
    setError('')
    try {
      const payload = {
        userId: user.id,
        deviceId,
        type,
        projectId: taskForAction.projectId || null,
        taskId: taskForAction.id
      }
      await createEvent(payload)

      await loadOutbox()

      const synced = await runSync('action')
      if (synced) {
        await loadOutbox()
        await loadEvents()
        await loadSummary()
      }

      // Синхронизируем статус задачи с действием (не блокируем UI при ошибке).
      const nextStatus = type === 'StartWork' || type === 'EndBreak'
        ? 'InProgress'
        : type === 'StartBreak' ? 'Paused' : 'Done'
      api.updateTask(taskForAction.id, { status: nextStatus })
        .then(() => loadTasks())
        .catch(() => {})

      requestBackgroundSync()
    } catch (e) { setError('Ошибка: ' + e.message) }
    finally { setLoading(false) }
  }, [user, deviceId, selectedTask, activeTask])

  async function handleSync() {
    setLoading(true)
    setError('')
    setSyncMessage('')
    setSyncing(true)
    try {
      const outboxBefore = await getOutbox()
      if (!outboxBefore.length) {
        setSyncMessage('Нечего синхронизировать — всё уже на сервере')
        setSyncing(false)
        return
      }
      setSyncMessage(`Отправка ${outboxBefore.length} записей...`)
      await syncOutbox({ apiBase: '' })
      await loadOutbox()
      await loadEvents()
      await loadSummary()
      await loadTasks()
      setSyncMessage('✓ Синхронизировано')
    } catch (e) {
      setError('Ошибка синхронизации: ' + e.message)
      setSyncMessage('✗ Ошибка синхронизации')
    } finally {
      setLoading(false)
      setSyncing(false)
      setTimeout(() => setSyncMessage(''), 5000)
    }
  }

  async function handleClearOutbox() {
    setLoading(true)
    setError('')
    try {
      const items = await getOutbox()
      await Promise.all(items.map(it => deleteOutboxEvent(it.Id)))
      await loadOutbox()
      setClearOutboxConfirm(false)
      setSyncMessage('✓ Очередь очищена')
      setTimeout(() => setSyncMessage(''), 5000)
    } catch (e) { setError('Не удалось очистить очередь: ' + e.message) }
    finally { setLoading(false) }
  }

  // ---------- Редактирование события (FR7) ----------

  async function handleUpdateEvent(ev) {
    setLoading(true)
    setError('')
    try {
      const outboxItem = outbox.find(o => o.Id === ev.id)
      if (outboxItem) {
        const updated = {
          ...outboxItem,
          Type: ev.type,
          Timestamp: ev.timestamp,
          ProjectId: ev.projectId || null,
          TaskId: ev.taskId || null
        }
        await updateOutboxEvent(updated)
        await loadOutbox()
      } else {
        await api.updateEvent(ev.id, {
          type: ev.type,
          timestamp: ev.timestamp,
          projectId: ev.projectId || null,
          taskId: ev.taskId || null
        })
        await loadEvents()
        await loadSummary()
      }
      setEditEvent(null)
    } catch (e) { setError('Ошибка обновления: ' + e.message) }
    finally { setLoading(false) }
  }

  async function handleDeleteEvent(ev) {
    setLoading(true)
    setError('')
    try {
      const outboxItem = outbox.find(o => o.Id === ev.id)
      if (outboxItem) {
        await deleteOutboxEvent(ev.id)
        await loadOutbox()
      } else {
        await api.deleteEvent(ev.id)
        await loadEvents()
        await loadSummary()
      }
      setDeleteConfirm(null)
    } catch (e) { setError('Ошибка удаления: ' + e.message) }
    finally { setLoading(false) }
  }

  // ---------- Подзадачи ----------

  async function openSubtasks(task) {
    setError('')
    setSubtaskTask(task)
    setSubtaskForm({ title: '', description: '', minutesSpent: 30 })
    try {
      setSubtasks(await api.getSubtasks(task.id) || [])
    } catch (e) { setError('Не удалось загрузить подзадачи: ' + e.message); setSubtasks([]) }
  }

  async function handleAddSubtask(e) {
    e.preventDefault()
    if (!subtaskTask) return
    setLoading(true)
    setError('')
    try {
      await api.addSubtask(subtaskTask.id, {
        title: subtaskForm.title,
        description: subtaskForm.description,
        minutesSpent: Number(subtaskForm.minutesSpent) || 0,
        isCompleted: true
      })
      setSubtaskForm({ title: '', description: '', minutesSpent: 30 })
      setSubtasks(await api.getSubtasks(subtaskTask.id) || [])
      await loadTasks()
    } catch (err) { setError('Ошибка добавления подзадачи: ' + err.message) }
    finally { setLoading(false) }
  }

  async function handleDeleteSubtask(subtaskId) {
    if (!subtaskTask) return
    try {
      await api.deleteSubtask(subtaskTask.id, subtaskId)
      setSubtasks(await api.getSubtasks(subtaskTask.id) || [])
      await loadTasks()
    } catch (err) { setError('Ошибка удаления подзадачи: ' + err.message) }
  }

  // ---------- Справочники ----------

  function getProjectName(id) {
    if (!id) return null
    return projects.find(p => p.id === id)?.name || null
  }

  function getTaskTitle(id) {
    if (!id) return null
    return tasks.find(t => t.id === id)?.title || null
  }

  // ---------- Рендер ----------

  const syncCount = outbox.length
  const progressPct = Math.min(100, Math.round((summary?.totalWorkMinutes || 0) / 480 * 100))
  const canStart = !!selectedTask?.canTrack && !['Done', 'Cancelled'].includes(selectedTask.status) && (statusKey === 'idle' || statusKey === 'done')

  return (
    <div className="dashboard">
      <header className="topbar">
        <div className="topbar-left">
          <h1>⏱ WorkTime</h1>
          <span className="role-badge">{user.role}</span>
        </div>
        <div className="topbar-right">
          <span className="user-name">{user.email}</span>
          <button className="btn btn-outline" onClick={onLogout}>Выйти</button>
        </div>
      </header>

      <div className="container">
        {error && (
          <div className="error-box" onClick={() => setError('')}>
            ⚠ {error}
          </div>
        )}

        {/* ===== Выбор проекта и задачи ===== */}
        <div className="card task-picker">
          <div className="card-header">
            <h2>Проект и задача</h2>
          </div>
          <div className="inline-form">
            <label>
              Проект:
              <ResponsiveSelect
                value={selectedProjectId}
                onChange={e => { setSelectedProjectId(e.target.value); setSelectedTaskId('') }}
                disabled={statusKey === 'working' || statusKey === 'break'}
              >
                <option value="">Все доступные проекты</option>
                {projects.map(p => (
                  <option key={p.id} value={p.id}>{p.name}</option>
                ))}
              </ResponsiveSelect>
            </label>
            <label>
              Задача:
              <ResponsiveSelect
                value={selectedTaskId}
                onChange={e => setSelectedTaskId(e.target.value)}
                disabled={statusKey === 'working' || statusKey === 'break'}
              >
                <option value="">Выберите задачу</option>
                {projectTasks
                  .filter(t => t.status !== 'Done' && t.status !== 'Cancelled')
                  .map(t => (
                    <option key={t.id} value={t.id}>
                      {t.projectName ? `${t.projectName}: ` : ''}{t.title}
                      {t.assigneeName ? ` (${t.assigneeName})` : ''}
                    </option>
                  ))}
              </ResponsiveSelect>
            </label>
            {selectedTask && (
              <button className="btn btn-small btn-outline" onClick={() => openSubtasks(selectedTask)}>
                📝 Подзадачи
              </button>
            )}
          </div>

          {projectTasks.length === 0 && (
            <p className="empty">
              Нет доступных задач. Задачи создаёт руководитель проекта или ответственный.
            </p>
          )}

          {activeTask && (
            <div className="active-task">
              <div>
                <b>Текущая задача:</b> {activeTask.title}
              </div>
              <div>
                <b>Найдено по задаче:</b> {formatDurationShort(activeTask.trackedMinutes || 0)}
                {activeTask.subtaskMinutes > 0 && (
                  <span className="project-desc"> · подзадачи: {formatDurationShort(activeTask.subtaskMinutes)}</span>
                )}
              </div>
              {activeTask.dueDate && (
                <div className="project-desc">Срок: {formatDateRu(activeTask.dueDate)}</div>
              )}
            </div>
          )}
        </div>

        {/* ===== Карточка статуса ===== */}
        <div className="status-card">
          <div className="status-header">
            <div className={`status-badge ${statusConfig.bg}`} style={{ borderColor: statusConfig.color }}>
              <span className="status-dot" style={{ background: statusConfig.color }}></span>
              {statusConfig.text}
            </div>
            {statusKey === 'working' && (
              <div className="timer-display">{formatDuration(elapsed)}</div>
            )}
          </div>

          {summary && (
            <div className="progress-section">
              <div className="progress-info">
                <span>{formatDurationShort(summary.totalWorkMinutes)}</span>
                <span>из 8 ч</span>
              </div>
              <div className="progress-bar">
                <div
                  className="progress-fill"
                  style={{
                    width: `${progressPct}%`,
                    background: progressPct >= 100 ? '#28a745' : progressPct >= 75 ? '#ffc107' : '#0f3460'
                  }}
                ></div>
              </div>
              <div className="progress-info">
                <span>{summary.remainingMinutes} мин до нормы</span>
              </div>
            </div>
          )}

          <div className="status-actions">
            <button
              className="btn btn-success btn-lg"
              onClick={() => handleAction('StartWork')}
              disabled={loading || !canStart}
            >
              ▶ Начать задачу
            </button>
            <button
              className="btn btn-warning btn-lg"
              onClick={() => handleAction('StartBreak')}
              disabled={loading || statusKey !== 'working' || !activeTask}
            >
              ⏸ Пауза
            </button>
            <button
              className="btn btn-info btn-lg"
              onClick={() => handleAction('EndBreak')}
              disabled={loading || statusKey !== 'break' || !activeTask}
            >
              ▶ Продолжить
            </button>
            <button
              className="btn btn-danger btn-lg"
              onClick={() => handleAction('EndWork')}
              disabled={loading || !activeTask || (statusKey !== 'working' && statusKey !== 'break')}
            >
              ■ Завершить задачу
            </button>
          </div>

          <div className="sync-row">
            <span className={`sync-dot ${syncCount > 0 ? 'pending' : 'ok'}`}></span>
            {syncing
              ? (syncMessage || 'Синхронизация...')
              : syncMessage
                ? syncMessage
                : syncCount > 0
                  ? `${syncCount} несохранённых записей`
                  : 'Всё синхронизировано'}
            <div className="sync-buttons">
              <button
                className="btn btn-small btn-primary"
                onClick={handleSync}
                disabled={loading || syncing}
              >
                {syncing ? 'Синхронизация...' : 'Синхронизировать'}
              </button>
              {syncCount > 0 && (
                <button
                  className="btn btn-small btn-outline btn-ghost"
                  onClick={() => setClearOutboxConfirm(true)}
                  disabled={loading || syncing}
                  title="Удалить все записи из очереди"
                >
                  Очистить
                </button>
              )}
            </div>
          </div>
        </div>

        {summary && (
          <div className="summary-grid">
            <SummaryCard value={`${summary.totalWorkHours} ч`} label="Отработано" icon="⏱" />
            <SummaryCard value={`${summary.totalBreakMinutes} мин`} label="Перерывы" icon="☕" />
            <SummaryCard value={`${summary.remainingMinutes} мин`} label="До 8 часов" icon="🎯" />
            <SummaryCard value={summary.days?.length || 0} label="Дней" icon="📅" />
          </div>
        )}

        {/* ===== История событий ===== */}
        <div className="card events-card">
          <div className="card-header">
            <h2>История работы по задачам</h2>
            <div className="period-selector">
              {['day', 'week', 'month'].map(p => (
                <button
                  key={p}
                  className={`btn btn-small btn-ghost ${period === p ? 'active' : ''}`}
                  onClick={() => setPeriod(p)}
                >
                  {p === 'day' ? 'День' : p === 'week' ? 'Неделя' : 'Месяц'}
                </button>
              ))}
            </div>
          </div>

          {filteredEvents.length === 0 && <p className="empty">Нет записей за этот период</p>}

          <ScrollableTable>
            <thead>
              <tr>
                <th>Дата и время</th>
                <th>Событие</th>
                <th>Проект</th>
                <th>Задача</th>
                <th>Статус</th>
                <th style={{ textAlign: 'right' }}>Действия</th>
              </tr>
            </thead>
            <tbody>
              {filteredEvents.map(ev => (
                <tr key={ev.id}>
                  <td>
                    {formatDateRu(ev.timestamp)} {formatTimeRu(ev.timestamp)}
                  </td>
                  <td>
                    <span className={`type-badge type-${ev.type.toLowerCase()}`}>
                      {TYPE_ICONS[ev.type]} {TYPE_LABELS[ev.type]}
                    </span>
                  </td>
                  <td>{getProjectName(ev.projectId) || '—'}</td>
                  <td>{ev.taskTitle || getTaskTitle(ev.taskId) || '—'}</td>
                  <td>
                    {ev.pending
                      ? <span className="badge-danger">○ Офлайн</span>
                      : <span className="badge-ok">✓ Сервер</span>
                    }
                  </td>
                  <td style={{ textAlign: 'right' }}>
                    {user.role !== 'Employee' && (
                      <>
                        <button
                          className="btn btn-small"
                          title="Редактировать"
                          onClick={() => setEditEvent({
                            ...ev,
                            type: ev.type,
                            timestamp: ev.timestamp,
                            projectId: ev.projectId,
                            taskId: ev.taskId
                          })}
                        >✏</button>
                        <button
                          className="btn btn-small btn-danger"
                          title="Удалить"
                          onClick={() => setDeleteConfirm(ev)}
                        >🗑</button>
                      </>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </ScrollableTable>
        </div>
      </div>

      {/* ===== Редактирование события ===== */}
      <Modal isOpen={!!editEvent} onClose={() => setEditEvent(null)} title="Редактировать запись">
        {editEvent && (
          <div className="edit-form">
            <div className="form-group">
              <label>Тип события</label>
              <ResponsiveSelect
                value={editEvent.type}
                onChange={e => setEditEvent({ ...editEvent, type: e.target.value })}
              >
                {Object.entries(TYPE_LABELS).map(([k, v]) => (
                  <option key={k} value={k}>{v}</option>
                ))}
              </ResponsiveSelect>
            </div>
            <div className="form-group">
              <label>Время</label>
              <input
                type="datetime-local"
                value={new Date(editEvent.timestamp).toISOString().slice(0, 16)}
                onChange={e => setEditEvent({ ...editEvent, timestamp: new Date(e.target.value).toISOString() })}
              />
            </div>
            <div className="form-group">
              <label>Задача</label>
              <ResponsiveSelect
                value={editEvent.taskId || ''}
                onChange={e => {
                  const task = tasks.find(t => t.id === e.target.value)
                  setEditEvent({
                    ...editEvent,
                    taskId: e.target.value || null,
                    projectId: task?.projectId || editEvent.projectId || null
                  })
                }}
              >
                <option value="">Без задачи</option>
                {tasks.map(t => (
                  <option key={t.id} value={t.id}>
                    {t.projectName ? `${t.projectName}: ` : ''}{t.title}
                  </option>
                ))}
              </ResponsiveSelect>
            </div>
            <div className="modal-actions">
              <button className="btn btn-small" onClick={() => setEditEvent(null)}>Отмена</button>
              <button
                className="btn btn-primary"
                onClick={() => handleUpdateEvent(editEvent)}
                disabled={loading}
              >Сохранить</button>
            </div>
          </div>
        )}
      </Modal>

      {/* ===== Подтверждение удаления ===== */}
      <Modal isOpen={!!deleteConfirm} onClose={() => setDeleteConfirm(null)} title="Удалить запись?">
        <p>Вы уверены, что хотите удалить запись "{TYPE_LABELS[deleteConfirm?.type]}"?</p>
        <div className="modal-actions">
          <button className="btn btn-small" onClick={() => setDeleteConfirm(null)}>Отмена</button>
          <button
            className="btn btn-danger"
            onClick={() => handleDeleteEvent(deleteConfirm)}
            disabled={loading}
          >Удалить</button>
        </div>
      </Modal>

      {/* ===== Очистка очереди ===== */}
      <Modal isOpen={clearOutboxConfirm} onClose={() => setClearOutboxConfirm(false)} title="Очистить очередь синхронизации?">
        <p>
          Из локальной очереди будут удалены все {syncCount} записей. Они <b>не будут отправлены</b> на сервер.
          Используйте, если записи зависли и не синхронизируются.
        </p>
        <div className="modal-actions">
          <button className="btn btn-small" onClick={() => setClearOutboxConfirm(false)}>Отмена</button>
          <button
            className="btn btn-danger"
            onClick={handleClearOutbox}
            disabled={loading}
          >Очистить</button>
        </div>
      </Modal>

      {/* ===== Подзадачи задачи ===== */}
      <Modal isOpen={!!subtaskTask} onClose={() => setSubtaskTask(null)} title={`Подзадачи: ${subtaskTask?.title || ''}`}>
        {subtaskTask && (
          <div>
            <ScrollableTable>
              <thead>
                <tr>
                  <th>Что сделано</th>
                  <th>Минут</th>
                  <th>Автор</th>
                  <th></th>
                </tr>
              </thead>
              <tbody>
                {subtasks.length === 0 && (
                  <tr><td colSpan="4" className="empty">Пока нет записей о работе</td></tr>
                )}
                {subtasks.map(s => (
                  <tr key={s.id}>
                    <td>
                      <b>{s.title}</b>
                      {s.description && <div className="project-desc">{s.description}</div>}
                    </td>
                    <td>{s.minutesSpent}</td>
                    <td>{s.userName || '—'}</td>
                    <td>
                      <button className="btn btn-small btn-danger" onClick={() => handleDeleteSubtask(s.id)}>✕</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </ScrollableTable>

            <form className="edit-form" onSubmit={handleAddSubtask}>
              <div className="form-group">
                <label>Что сделано</label>
                <input
                  type="text" required placeholder="Например: сверстал экран входа"
                  value={subtaskForm.title}
                  onChange={e => setSubtaskForm({ ...subtaskForm, title: e.target.value })}
                />
              </div>
              <div className="form-group">
                <label>Описание</label>
                <textarea
                  rows="3" placeholder="Подробности выполненной работы"
                  value={subtaskForm.description}
                  onChange={e => setSubtaskForm({ ...subtaskForm, description: e.target.value })}
                />
              </div>
              <div className="form-group">
                <label>Затрачено минут</label>
                <input
                  type="number" min="0" step="5"
                  value={subtaskForm.minutesSpent}
                  onChange={e => setSubtaskForm({ ...subtaskForm, minutesSpent: e.target.value })}
                />
              </div>
              <div className="modal-actions">
                <button type="submit" className="btn btn-primary" disabled={loading}>
                  Добавить подзадачу
                </button>
              </div>
            </form>
          </div>
        )}
      </Modal>
    </div>
  )
}

// ============================================================
// Вспомогательные компоненты
// ============================================================

function SummaryCard({ value, label, icon }) {
  return (
    <div className="summary-card">
      <div className="summary-icon">{icon}</div>
      <div className="summary-value">{value}</div>
      <div className="summary-label">{label}</div>
    </div>
  )
}
