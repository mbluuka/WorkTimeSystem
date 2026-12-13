import React, { useState, useEffect } from 'react'
import { api } from '../api'

// ============================================================
// Вспомогательные функции
// ============================================================

function formatDurationShort(minutes) {
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  if (h === 0) return `${m} мин`
  if (m === 0) return `${h} ч`
  return `${h} ч ${m} мин`
}

function isoDate(d) {
  return d.toISOString().slice(0, 10)
}

const TASK_STATUSES = [
  { value: 'New', label: 'Новая' },
  { value: 'InProgress', label: 'В работе' },
  { value: 'Paused', label: 'Пауза' },
  { value: 'Done', label: 'Выполнена' },
  { value: 'Cancelled', label: 'Отменена' }
]

function statusLabel(status) {
  return TASK_STATUSES.find(s => s.value === status)?.label || status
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
          <button className="btn btn-small" onClick={onClose}>Закрыть</button>
        </div>
      </div>
    </div>
  )
}

// ============================================================
// Основной компонент ManagerView
// ============================================================

export default function ManagerView({ user }) {
  const [projects, setProjects] = useState([])
  const [users, setUsers] = useState([])
  const [tasks, setTasks] = useState([])
  const [teamReport, setTeamReport] = useState(null)
  const [teamByProject, setTeamByProject] = useState(null)
  const [taskReport, setTaskReport] = useState(null)
  const [from, setFrom] = useState(() => isoDate(new Date(Date.now() - 7 * 86400000)))
  const [to, setTo] = useState(() => isoDate(new Date()))
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [tab, setTab] = useState('projects')

  // Проекты
  const [newProject, setNewProject] = useState({ name: '', description: '' })
  const [membersProject, setMembersProject] = useState(null)
  const [members, setMembers] = useState([])
  const [memberForm, setMemberForm] = useState({ userId: '', projectRole: 'Member' })

  // Задачи
  const [tasksProjectId, setTasksProjectId] = useState('')
  const [newTask, setNewTask] = useState({
    title: '', description: '', assigneeId: '', durationDays: 7
  })

  useEffect(() => {
    loadProjects()
    loadUsers()
    loadReports()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  useEffect(() => {
    if (tasksProjectId) loadTasks(tasksProjectId)
    else setTasks([])
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tasksProjectId])

  // ---------- Загрузка ----------

  async function loadProjects() {
    try { setProjects(await api.getProjects() || []) }
    catch (e) { setError('Ошибка загрузки проектов: ' + e.message) }
  }

  async function loadUsers() {
    try { setUsers(await api.getUsers() || []) }
    catch (e) { setError('Ошибка загрузки пользователей: ' + e.message) }
  }

  async function loadTasks(projectId) {
    try { setTasks(await api.getProjectTasks(projectId) || []) }
    catch (e) { setError('Ошибка загрузки задач: ' + e.message) }
  }

  async function loadReports() {
    setLoading(true)
    setError('')
    try {
      const fromIso = new Date(`${from}T00:00:00`).toISOString()
      const toIso = new Date(`${to}T23:59:59`).toISOString()

      const [team, byProject, byTask] = await Promise.all([
        api.getTeamReport(fromIso, toIso).catch(() => null),
        api.getTeamReportByProject(fromIso, toIso).catch(() => null),
        api.getTaskReport(fromIso, toIso).catch(() => null)
      ])

      setTeamReport(team)
      setTeamByProject(byProject)
      setTaskReport(byTask)
    } finally {
      setLoading(false)
    }
  }

  // ---------- Проекты ----------

  async function handleCreateProject(e) {
    e.preventDefault()
    setError('')
    try {
      await api.createProject(newProject)
      setNewProject({ name: '', description: '' })
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  // ---------- Участники ----------

  async function openMembers(project) {
    setError('')
    setMembersProject(project)
    setMemberForm({ userId: '', projectRole: 'Member' })
    try {
      setMembers(await api.getProjectMembers(project.id) || [])
    } catch (err) { setError(err.message); setMembers([]) }
  }

  async function handleAddMember() {
    if (!memberForm.userId || !membersProject) return
    setError('')
    try {
      await api.addProjectMember(membersProject.id, memberForm.userId, memberForm.projectRole)
      setMembers(await api.getProjectMembers(membersProject.id) || [])
      setMemberForm({ userId: '', projectRole: 'Member' })
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  async function handleChangeMemberRole(member, projectRole) {
    if (!membersProject) return
    try {
      await api.updateProjectMember(membersProject.id, member.userId, projectRole)
      setMembers(await api.getProjectMembers(membersProject.id) || [])
    } catch (err) { setError(err.message) }
  }

  async function handleRemoveMember(member) {
    if (!membersProject) return
    try {
      await api.removeProjectMember(membersProject.id, member.userId)
      setMembers(await api.getProjectMembers(membersProject.id) || [])
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  // ---------- Задачи ----------

  async function handleCreateTask(e) {
    e.preventDefault()
    if (!tasksProjectId) { setError('Сначала выберите проект'); return }
    setError('')
    setLoading(true)
    try {
      await api.createTask({
        projectId: tasksProjectId,
        title: newTask.title,
        description: newTask.description,
        assigneeId: newTask.assigneeId || null,
        durationDays: Number(newTask.durationDays) || null
      })
      setNewTask({ title: '', description: '', assigneeId: '', durationDays: 7 })
      await loadTasks(tasksProjectId)
      await loadProjects()
    } catch (err) { setError(err.message) }
    finally { setLoading(false) }
  }

  async function handleTaskStatus(task, status) {
    try {
      await api.updateTask(task.id, { status })
      await loadTasks(tasksProjectId)
    } catch (err) { setError(err.message) }
  }

  async function handleDeleteTask(task) {
    if (!confirm(`Удалить задачу «${task.title}»?`)) return
    try {
      await api.deleteTask(task.id)
      await loadTasks(tasksProjectId)
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  const membersProjectData = projects.find(p => p.id === membersProject?.id)
  const selectedProject = projects.find(p => p.id === tasksProjectId)
  const projectMembers = membersProjectData
    ? members.filter(m => m.userId !== membersProjectData.managerId)
    : members

  return (
    <div className="manager-view">
      <div className="tabs">
        <button className={`tab ${tab === 'projects' ? 'active' : ''}`} onClick={() => setTab('projects')}>Проекты</button>
        <button className={`tab ${tab === 'tasks' ? 'active' : ''}`} onClick={() => setTab('tasks')}>Задачи</button>
        <button className={`tab ${tab === 'reports' ? 'active' : ''}`} onClick={() => setTab('reports')}>Отчёты</button>
        <button className={`tab ${tab === 'team' ? 'active' : ''}`} onClick={() => setTab('team')}>Сотрудники</button>
      </div>

      {error && <div className="error-box" onClick={() => setError('')}>⚠ {error}</div>}

      {/* ===== Проекты ===== */}
      {tab === 'projects' && (
        <div className="card">
          <h2>Мои проекты</h2>
          <form className="inline-form" onSubmit={handleCreateProject}>
            <input
              type="text" placeholder="Название проекта" required
              value={newProject.name}
              onChange={e => setNewProject({ ...newProject, name: e.target.value })}
            />
            <input
              type="text" placeholder="Описание"
              value={newProject.description}
              onChange={e => setNewProject({ ...newProject, description: e.target.value })}
            />
            <button type="submit" className="btn btn-primary">Создать проект</button>
          </form>

          <table className="table">
            <thead>
              <tr>
                <th>Проект</th>
                <th>Руководитель</th>
                <th>Моя роль</th>
                <th>Участников</th>
                <th>Задач</th>
                <th>Действия</th>
              </tr>
            </thead>
            <tbody>
              {projects.length === 0 && (
                <tr><td colSpan="6" className="empty">Проектов пока нет</td></tr>
              )}
              {projects.map(p => (
                <tr key={p.id}>
                  <td>
                    <b>{p.name}</b>
                    {p.description && <div className="project-desc">{p.description}</div>}
                  </td>
                  <td>{p.managerName || '—'}</td>
                  <td><span className="role-badge">{p.myRole}</span></td>
                  <td>{p.memberCount ?? 0}</td>
                  <td>{p.taskCount ?? 0}</td>
                  <td>
                    <button className="btn btn-small" onClick={() => openMembers(p)}>Участники</button>
                    <button
                      className="btn btn-small"
                      onClick={() => { setTasksProjectId(p.id); setTab('tasks') }}
                    >Задачи</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {/* ===== Задачи ===== */}
      {tab === 'tasks' && (
        <div className="card">
          <h2>Задачи проекта</h2>

          <div className="inline-form" style={{ marginBottom: 12 }}>
            <label>
              Проект:
              <select value={tasksProjectId} onChange={e => setTasksProjectId(e.target.value)}>
                <option value="">Выберите проект</option>
                {projects.map(p => (
                  <option key={p.id} value={p.id}>{p.name}</option>
                ))}
              </select>
            </label>
          </div>

          {selectedProject?.canManageTasks && (
            <form className="edit-form" onSubmit={handleCreateTask} style={{ marginBottom: 16 }}>
              <div className="inline-form">
                <input
                  type="text" placeholder="Название задачи" required
                  value={newTask.title}
                  onChange={e => setNewTask({ ...newTask, title: e.target.value })}
                />
                <input
                  type="text" placeholder="Описание"
                  value={newTask.description}
                  onChange={e => setNewTask({ ...newTask, description: e.target.value })}
                />
                <select
                  value={newTask.assigneeId}
                  onChange={e => setNewTask({ ...newTask, assigneeId: e.target.value })}
                >
                  <option value="">Общий пул проекта</option>
                  {members.length > 0
                    ? members.map(m => (
                        <option key={m.userId} value={m.userId}>{m.fullName || m.email}</option>
                      ))
                    : users.map(u => (
                        <option key={u.id} value={u.id}>{u.fullName || u.email}</option>
                      ))}
                </select>
                <label>
                  Срок, дней:
                  <input
                    type="number" min="1" step="1" style={{ width: 80 }}
                    value={newTask.durationDays}
                    onChange={e => setNewTask({ ...newTask, durationDays: e.target.value })}
                  />
                </label>
                <button type="submit" className="btn btn-primary" disabled={loading}>
                  Создать задачу
                </button>
              </div>
              {members.length === 0 && (
                <p className="project-desc">
                  Список участников загрузится после открытия «Участники» — или назначьте задачу общему пулу.
                </p>
              )}
            </form>
          )}

          <table className="table">
            <thead>
              <tr>
                <th>Задача</th>
                <th>Исполнитель</th>
                <th>Срок</th>
                <th>Статус</th>
                <th>Время</th>
                <th>Подзадачи</th>
                <th>Действия</th>
              </tr>
            </thead>
            <tbody>
              {tasks.length === 0 && (
                <tr><td colSpan="7" className="empty">Задач нет или проект не выбран</td></tr>
              )}
              {tasks.map(t => (
                <tr key={t.id}>
                  <td>
                    <b>{t.title}</b>
                    {t.description && <div className="project-desc">{t.description}</div>}
                  </td>
                  <td>{t.assigneeName || 'Общий пул'}</td>
                  <td>
                    {new Date(t.startDate).toLocaleDateString('ru-RU')} — {new Date(t.dueDate).toLocaleDateString('ru-RU')}
                  </td>
                  <td>
                    <select value={t.status} onChange={e => handleTaskStatus(t, e.target.value)}>
                      {TASK_STATUSES.map(s => (
                        <option key={s.value} value={s.value}>{s.label}</option>
                      ))}
                    </select>
                  </td>
                  <td>
                    {formatDurationShort(t.trackedMinutes || 0)}
                    {t.subtaskMinutes > 0 && (
                      <div className="project-desc">подзадачи: {formatDurationShort(t.subtaskMinutes)}</div>
                    )}
                  </td>
                  <td>{t.subtaskCount}</td>
                  <td>
                    {t.canManage && (
                      <button className="btn btn-small btn-danger" onClick={() => handleDeleteTask(t)}>Удалить</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {/* ===== Отчёты ===== */}
      {tab === 'reports' && (
        <>
          <div className="card">
            <div className="card-header">
              <h2>📊 Отчёты</h2>
              <div className="report-controls">
                <label>С: <input type="date" value={from} onChange={e => setFrom(e.target.value)} /></label>
                <label>По: <input type="date" value={to} onChange={e => setTo(e.target.value)} /></label>
                <button className="btn btn-primary" onClick={loadReports} disabled={loading}>
                  {loading ? 'Загрузка...' : 'Сформировать'}
                </button>
              </div>
            </div>

            {taskReport && (
              <>
                <h3>Время по задачам</h3>
                <div className="summary-grid">
                  <SummaryCard value={formatDurationShort(taskReport.totalTrackedMinutes || 0)} label="Таймер" icon="⏱" />
                  <SummaryCard value={formatDurationShort(taskReport.totalSubtaskMinutes || 0)} label="Подзадачи" icon="📝" />
                  <SummaryCard value={taskReport.tasks?.length || 0} label="Задач" icon="📋" />
                </div>
                <table className="table">
                  <thead>
                    <tr>
                      <th>Задача</th>
                      <th>Проект</th>
                      <th>Исполнитель</th>
                      <th>Таймер</th>
                      <th>Подзадачи</th>
                      <th>Статус</th>
                    </tr>
                  </thead>
                  <tbody>
                    {taskReport.tasks?.length === 0 && (
                      <tr><td colSpan="6" className="empty">Нет данных за выбранный период</td></tr>
                    )}
                    {taskReport.tasks?.map(t => (
                      <tr key={t.taskId}>
                        <td>{t.title}</td>
                        <td>{t.projectName || '—'}</td>
                        <td>{t.assigneeName || 'Общий пул'}</td>
                        <td>{formatDurationShort(t.trackedMinutes || 0)}</td>
                        <td>{formatDurationShort(t.subtaskMinutes || 0)}</td>
                        <td>{statusLabel(t.status)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </>
            )}
          </div>

          {teamReport && (
            <div className="card">
              <h2>Сводка по команде</h2>
              <table className="table">
                <thead>
                  <tr>
                    <th>Сотрудник</th>
                    <th>Часов</th>
                    <th>Перерывов (мин)</th>
                    <th>Дней</th>
                  </tr>
                </thead>
                <tbody>
                  {teamReport.employees?.map(emp => (
                    <tr key={emp.userId}>
                      <td>{emp.userName}</td>
                      <td>{formatDurationShort(emp.totalWorkMinutes)}</td>
                      <td>{emp.totalBreakMinutes}</td>
                      <td>{emp.daysWorked}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {teamByProject && teamByProject.projects?.length > 0 && (
            <div className="card">
              <h2>По проектам</h2>
              {teamByProject.projects.map(proj => (
                <div key={proj.projectId} className="project-summary">
                  <h3>{proj.projectName}</h3>
                  <div className="summary-grid">
                    <SummaryCard value={formatDurationShort(proj.totalWorkMinutes)} label="Часов" icon="⏱" />
                    <SummaryCard value={`${proj.employeeCount}`} label="Сотрудников" icon="👥" />
                  </div>
                </div>
              ))}
            </div>
          )}
        </>
      )}

      {/* ===== Сотрудники ===== */}
      {tab === 'team' && (
        <div className="card">
          <h2>👥 Сотрудники</h2>
          <table className="table">
            <thead>
              <tr>
                <th>Email</th>
                <th>ФИО</th>
                <th>Роль</th>
              </tr>
            </thead>
            <tbody>
              {users.map(u => (
                <tr key={u.id}>
                  <td>{u.email}</td>
                  <td>{u.fullName || '—'}</td>
                  <td><span className="role-badge">{u.role}</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {/* ===== Участники проекта ===== */}
      <Modal isOpen={!!membersProject} onClose={() => setMembersProject(null)} title={`Участники: ${membersProject?.name || ''}`}>
        {membersProject && (
          <div>
            <div className="inline-form" style={{ marginBottom: 12 }}>
              <select
                value={memberForm.userId}
                onChange={e => setMemberForm({ ...memberForm, userId: e.target.value })}
              >
                <option value="">Выберите пользователя</option>
                {users.map(u => (
                  <option key={u.id} value={u.id}>{u.fullName || u.email}</option>
                ))}
              </select>
              <select
                value={memberForm.projectRole}
                onChange={e => setMemberForm({ ...memberForm, projectRole: e.target.value })}
              >
                <option value="Member">Рабочий</option>
                <option value="Responsible">Ответственный</option>
              </select>
              <button className="btn btn-small btn-primary" onClick={handleAddMember} disabled={!memberForm.userId}>
                Добавить
              </button>
            </div>

            <table className="table">
              <thead>
                <tr><th>ФИО</th><th>Email</th><th>Проектная роль</th><th></th></tr>
              </thead>
              <tbody>
                {members.length === 0 && <tr><td colSpan="4" className="empty">Нет участников</td></tr>}
                {projectMembers.map(m => (
                  <tr key={m.userId}>
                    <td>{m.fullName || '—'}</td>
                    <td>{m.email}</td>
                    <td>
                      <select
                        value={m.projectRole}
                        onChange={e => handleChangeMemberRole(m, e.target.value)}
                      >
                        <option value="Member">Рабочий</option>
                        <option value="Responsible">Ответственный</option>
                      </select>
                    </td>
                    <td>
                      <button className="btn btn-small btn-danger" onClick={() => handleRemoveMember(m)}>✕</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p className="project-desc">
              Ответственный создаёт задачи проекта и назначает исполнителей; руководитель проекта
              (создатель) назначает ответственных.
            </p>
          </div>
        )}
      </Modal>
    </div>
  )
}

function SummaryCard({ value, label, icon }) {
  return (
    <div className="summary-card">
      <div className="summary-icon">{icon}</div>
      <div className="summary-value">{value}</div>
      <div className="summary-label">{label}</div>
    </div>
  )
}
