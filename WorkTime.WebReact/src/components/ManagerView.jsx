import React, { useState, useEffect } from 'react'
import ScrollableTable from './ScrollableTable'
import ResponsiveSelect from './ResponsiveSelect'
import { api } from '../api'
import MultiSelect from './MultiSelect'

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

const PROJECT_ROLES = [
  { value: 'Member', label: 'Исполнитель' },
  { value: 'Responsible', label: 'Ответственный' }
]

function projectRoleLabel(role) {
  if (role === 'Manager') return 'Руководитель'
  return PROJECT_ROLES.find(r => r.value === role)?.label || role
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

  // Задачи
  const [tasksProjectId, setTasksProjectId] = useState('')
  // Задачу создают сразу с составом: проект выбирается в форме, ответственный
  // и участники — в мультивыборе (себя добавить тоже можно).
  const [newTask, setNewTask] = useState({
    title: '', description: '', assigneeId: '', durationDays: 7, memberIds: []
  })
  // Участники выбранного проекта — для назначения исполнителей задачи
  const [taskMembers, setTaskMembers] = useState([])
  // Редактирование состава уже созданной задачи
  const [membersTask, setMembersTask] = useState(null)
  const [membersTaskForm, setMembersTaskForm] = useState({ memberIds: [], assigneeId: '' })

  useEffect(() => {
    loadProjects()
    loadUsers()
    loadReports()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  useEffect(() => {
    if (tasksProjectId) {
      loadTasks(tasksProjectId)
      loadProjectMembers(tasksProjectId)
    } else {
      setTasks([])
      setTaskMembers([])
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tasksProjectId])

  // Переход со вкладки «Проекты» на конкретный проект: подставляем его в
  // форму создания задачи. Смена проекта внутри формы идёт через onChange.
  function openProjectTasks(project) {
    setTasksProjectId(project.id)
    setNewTask(prev => ({
      ...prev, projectId: project.id, assigneeId: '', memberIds: []
    }))
    setTab('tasks')
  }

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

  async function loadProjectMembers(projectId) {
    try { setTaskMembers(await api.getProjectMembers(projectId) || []) }
    catch { setTaskMembers([]) }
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
    try {
      setMembers(await api.getProjectMembers(project.id) || [])
    } catch (err) { setError(err.message); setMembers([]) }
  }

  // Изменение состава проекта прямо из выпадающего списка:
  // добавленные пользователи получают роль «Исполнитель».
  async function handleMembersSelectionChange(selectedIds) {
    if (!membersProject) return
    const currentIds = members.map(m => m.userId)
    const toAdd = selectedIds.filter(id => !currentIds.includes(id))
    const toRemove = members.filter(m => !selectedIds.includes(m.userId))

    setError('')
    try {
      for (const userId of toAdd) {
        await api.addProjectMember(membersProject.id, userId, 'Member')
      }
      for (const m of toRemove) {
        await api.removeProjectMember(membersProject.id, m.userId)
      }
      setMembers(await api.getProjectMembers(membersProject.id) || [])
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

  // Задачу создают целиком в форме: проект, ответственный и участники
  // (в том числе сам создатель). Ответственный всегда остаётся участником.
  async function handleCreateTask(e) {
    e.preventDefault()
    if (!newTask.projectId) { setError('Сначала выберите проект'); return }
    setError('')
    setLoading(true)
    try {
      const memberIds = newTask.assigneeId && !newTask.memberIds.includes(newTask.assigneeId)
        ? [...newTask.memberIds, newTask.assigneeId]
        : newTask.memberIds

      await api.createTask({
        projectId: newTask.projectId,
        title: newTask.title,
        description: newTask.description,
        assigneeId: newTask.assigneeId || null,
        memberIds,
        durationDays: Number(newTask.durationDays) || null
      })
      setNewTask({ title: '', description: '', assigneeId: '', durationDays: 7, memberIds: [] })
      await loadTasks(newTask.projectId)
      await loadProjects()
    } catch (err) { setError(err.message) }
    finally { setLoading(false) }
  }

  function openTaskMembers(task) {
    setError('')
    setMembersTask(task)
    const assigneeId = task.assigneeId || ''
    const memberIds = (task.members || []).map(m => m.userId)
    // Ответственный всегда входит в состав участников задачи.
    if (assigneeId && !memberIds.includes(assigneeId))
      memberIds.push(assigneeId)
    setMembersTaskForm({ memberIds, assigneeId })
  }

  async function handleSaveTaskMembers() {
    if (!membersTask) return
    setError('')
    try {
      await api.updateTask(membersTask.id, {
        assigneeId: membersTaskForm.assigneeId || null,
        clearAssignee: !membersTaskForm.assigneeId,
        memberIds: membersTaskForm.memberIds
      })
      setMembersTask(null)
      await loadTasks(tasksProjectId)
    } catch (err) { setError(err.message) }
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
  const projectMembers = members

  // Составом проекта управляет только ответственный в этом проекте.
  // Admin/Director управляют везде. Собственную роль менять нельзя.
  const isProjectAdmin = user?.role === 'Admin' || user?.role === 'Director'
  const canCreateProject = isProjectAdmin
  const canEditMembers = isProjectAdmin || membersProjectData?.myRole === 'Responsible'
  const canEditRole = (m) =>
    m.canEditRole ?? (canEditMembers && m.userId !== user?.id)

  // Список исполнителей для формы задачи: участники проекта + руководитель.
  const taskAssigneeOptions = [
    ...taskMembers.map(m => ({
      userId: m.userId,
      label: m.fullName || m.email,
      isManager: m.userId === selectedProject?.managerId
    })),
    ...(selectedProject?.managerId && !taskMembers.some(m => m.userId === selectedProject.managerId)
      ? [{ userId: selectedProject.managerId, label: selectedProject.managerName || 'Руководитель', isManager: true }]
      : [])
  ]

  // Кандидаты в участники проекта: все сотрудники.
  const projectMemberOptions = users.map(u => ({ userId: u.id, label: u.fullName || u.email }))

  const tabs = [
    { id: 'projects', label: 'Проекты' },
    { id: 'tasks', label: 'Задачи' },
    { id: 'reports', label: 'Отчёты' },
    { id: 'team', label: 'Сотрудники' }
  ]

  return (
    <div className="manager-view">
      <div className="tabs">
        {tabs.map(t => (
          <button
            key={t.id}
            className={`tab ${tab === t.id ? 'active' : ''}`}
            onClick={() => setTab(t.id)}
          >{t.label}</button>
        ))}
      </div>

      {error && <div className="error-box" onClick={() => setError('')}>⚠ {error}</div>}

      {/* ===== Проекты ===== */}
      {tab === 'projects' && (
        <div className="card">
          <h2>Мои проекты</h2>

          {/* Проекты создаёт Admin или Director; менеджеру форма недоступна. */}
          {canCreateProject && (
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
          )}

          <ScrollableTable>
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
                      onClick={() => openProjectTasks(p)}
                    >Задачи</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </ScrollableTable>
        </div>
      )}

      {/* ===== Задачи ===== */}
      {tab === 'tasks' && (
        <div className="card">
          <h2>Задачи</h2>

          <form className="edit-form" onSubmit={handleCreateTask} style={{ marginBottom: 16 }}>
            <div className="inline-form">
              <label>
                Проект:
                <ResponsiveSelect
                  value={newTask.projectId}
                  required
                  onChange={e => {
                    const projectId = e.target.value
                    setNewTask(prev => ({ ...prev, projectId, assigneeId: '', memberIds: [] }))
                    setTasksProjectId(projectId)
                  }}
                >
                  <option value="">Выберите проект</option>
                  {projects.map(p => (
                    <option key={p.id} value={p.id}>{p.name}</option>
                  ))}
                </ResponsiveSelect>
              </label>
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
              <label>
                Срок, дней:
                <input
                  type="number" min="1" step="1" style={{ width: 80 }}
                  value={newTask.durationDays}
                  onChange={e => setNewTask({ ...newTask, durationDays: e.target.value })}
                />
              </label>
            </div>

            <div className="form-group">
              <label>Ответственный</label>
              <ResponsiveSelect
                value={newTask.assigneeId}
                onChange={e => setNewTask(prev => {
                  const assigneeId = e.target.value
                  const memberIds = assigneeId && !prev.memberIds.includes(assigneeId)
                    ? [...prev.memberIds, assigneeId]
                    : prev.memberIds
                  return { ...prev, assigneeId, memberIds }
                })}
              >
                <option value="">Без ответственного</option>
                {taskAssigneeOptions.map(m => (
                  <option key={m.userId} value={m.userId}>{m.label}</option>
                ))}
              </ResponsiveSelect>
            </div>

            <div className="form-group">
              <label>Участники (можно выбрать несколько, в том числе себя):</label>
              <MultiSelect
                options={taskAssigneeOptions}
                selected={newTask.memberIds}
                onChange={ids => setNewTask(prev => ({ ...prev, memberIds: ids }))}
                currentUserId={user?.id}
                lockedIds={newTask.assigneeId ? [newTask.assigneeId] : []}
                lockedHint="ответственный"
                emptyHint="В проекте нет участников — задача будет доступна всем сотрудникам проекта."
              />
            </div>

            <button type="submit" className="btn btn-primary" disabled={loading}>
              Создать задачу
            </button>
          </form>

          <ScrollableTable>
            <thead>
              <tr>
                <th>Задача</th>
                <th>Ответственный</th>
                <th>Участники</th>
                <th>Срок</th>
                <th>Статус</th>
                <th>Время</th>
                <th>Подзадачи</th>
                <th>Действия</th>
              </tr>
            </thead>
            <tbody>
              {tasks.length === 0 && (
                <tr><td colSpan="8" className="empty">Задач нет или проект не выбран</td></tr>
              )}
              {tasks.map(t => (
                <tr key={t.id}>
                  <td>
                    <b>{t.title}</b>
                    {t.description && <div className="project-desc">{t.description}</div>}
                  </td>
                  <td>{t.assigneeName || '—'}</td>
                  <td>
                    {t.members?.length
                      ? t.members.map(m => m.fullName || m.email).join(', ')
                      : <span className="project-desc">общий пул</span>}
                  </td>
                  <td>
                    {new Date(t.startDate).toLocaleDateString('ru-RU')} — {new Date(t.dueDate).toLocaleDateString('ru-RU')}
                  </td>
                  <td>
                    <ResponsiveSelect value={t.status} onChange={e => handleTaskStatus(t, e.target.value)}>
                      {TASK_STATUSES.map(s => (
                        <option key={s.value} value={s.value}>{s.label}</option>
                      ))}
                    </ResponsiveSelect>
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
                      <>
                        <button className="btn btn-small" onClick={() => openTaskMembers(t)}>Участники</button>
                        <button className="btn btn-small btn-danger" onClick={() => handleDeleteTask(t)}>Удалить</button>
                      </>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </ScrollableTable>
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
                <ScrollableTable>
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
                </ScrollableTable>
              </>
            )}
          </div>

          {teamReport && (
            <div className="card">
              <h2>Сводка по команде</h2>
              <ScrollableTable>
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
              </ScrollableTable>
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
          <ScrollableTable>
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
          </ScrollableTable>
        </div>
      )}

      {/* ===== Участники задачи ===== */}
      <Modal isOpen={!!membersTask} onClose={() => setMembersTask(null)} title={`Участники задачи: ${membersTask?.title || ''}`}>
        {membersTask && (
          <div>
            <div className="form-group">
              <label>Ответственный</label>
              <ResponsiveSelect
                value={membersTaskForm.assigneeId}
                onChange={e => setMembersTaskForm(prev => {
                  const assigneeId = e.target.value
                  const memberIds = assigneeId && !prev.memberIds.includes(assigneeId)
                    ? [...prev.memberIds, assigneeId]
                    : prev.memberIds
                  return { ...prev, assigneeId, memberIds }
                })}
              >
                <option value="">Без ответственного</option>
                {taskAssigneeOptions.map(m => (
                  <option key={m.userId} value={m.userId}>{m.label}</option>
                ))}
              </ResponsiveSelect>
            </div>

            <div className="form-group">
              <label>Участники (можно выбрать несколько, в том числе себя):</label>
              <MultiSelect
                options={taskAssigneeOptions}
                selected={membersTaskForm.memberIds}
                onChange={ids => setMembersTaskForm(prev => ({ ...prev, memberIds: ids }))}
                currentUserId={user?.id}
                lockedIds={membersTaskForm.assigneeId ? [membersTaskForm.assigneeId] : []}
                lockedHint="ответственный"
                emptyHint="В проекте нет участников — задача доступна всем сотрудникам проекта."
              />
            </div>

            <div className="modal-actions">
              <button className="btn btn-small btn-primary" onClick={handleSaveTaskMembers}>Сохранить</button>
              <button className="btn btn-small" onClick={() => setMembersTask(null)}>Отмена</button>
            </div>
          </div>
        )}
      </Modal>

      {/* ===== Участники проекта ===== */}
      <Modal isOpen={!!membersProject} onClose={() => setMembersProject(null)} title={`Участники: ${membersProject?.name || ''}`}>
        {membersProject && (
          <div>
            {canEditMembers && (
              <div className="form-group">
                <label>Состав участников:</label>
                <MultiSelect
                  options={projectMemberOptions}
                  selected={projectMembers.map(m => m.userId)}
                  onChange={handleMembersSelectionChange}
                  currentUserId={user?.id}
                  emptyHint="Все пользователи уже добавлены в проект."
                />
              </div>
            )}

            <ScrollableTable>
              <thead>
                <tr><th>ФИО</th><th>Проектная роль</th><th></th></tr>
              </thead>
              <tbody>
                {projectMembers.length === 0 && <tr><td colSpan="3" className="empty">Нет участников</td></tr>}
                {projectMembers.map(m => (
                  <tr key={m.userId}>
                    <td>{m.fullName || m.email}</td>
                    <td>
                      {canEditRole(m) ? (
                        <ResponsiveSelect
                          value={m.projectRole}
                          onChange={e => handleChangeMemberRole(m, e.target.value)}
                        >
                          {PROJECT_ROLES.map(r => (
                            <option key={r.value} value={r.value}>{r.label}</option>
                          ))}
                        </ResponsiveSelect>
                      ) : (
                        <span className="role-badge">{projectRoleLabel(m.projectRole)}</span>
                      )}
                    </td>
                    <td>
                      {canEditRole(m) && (
                        <button className="btn btn-small btn-danger" onClick={() => handleRemoveMember(m)}>✕</button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </ScrollableTable>
            <p className="project-desc">
              {canEditMembers
                ? 'Вы отвечаете за этот проект: добавляйте участников и меняйте их роли. Собственную роль и своё участие менять нельзя — это делает Admin или Director.'
                : 'Составом проекта управляет ответственный этого проекта, Admin или Director.'}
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
