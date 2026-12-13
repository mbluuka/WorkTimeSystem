import React, { useState, useEffect } from 'react'
import { api } from '../api'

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
          <button type="button" className="btn btn-small" onClick={onClose}>Закрыть</button>
        </div>
      </div>
    </div>
  )
}

const ROLES = [
  { value: 'Employee', label: 'Сотрудник' },
  { value: 'Manager', label: 'Руководитель' },
  { value: 'Admin', label: 'Администратор' },
  { value: 'Director', label: 'Директор (все права)' }
]

const PROJECT_ROLES = [
  { value: 'Member', label: 'Рабочий' },
  { value: 'Responsible', label: 'Ответственный' }
]

const TYPE_LABELS = {
  StartWork: 'Старт задачи',
  StartBreak: 'Пауза',
  EndBreak: 'Продолжение',
  EndWork: 'Завершение задачи'
}

function isoDate(d) {
  return d.toISOString().slice(0, 10)
}

export default function AdminView({ user }) {
  const [users, setUsers] = useState([])
  const [auditLogs, setAuditLogs] = useState([])
  const [projects, setProjects] = useState([])
  const [tab, setTab] = useState('users')
  const [error, setError] = useState('')
  const [newUser, setNewUser] = useState({ email: '', password: '', fullName: '', role: 'Employee' })
  const [newProject, setNewProject] = useState({ name: '', description: '' })
  const [editUser, setEditUser] = useState(null)
  const [editProject, setEditProject] = useState(null)
  const [deleteProjectConfirm, setDeleteProjectConfirm] = useState(null)

  // История записей: список + фильтр по пользователю и датам
  const [events, setEvents] = useState([])
  const [histUserId, setHistUserId] = useState('')
  const [histFrom, setHistFrom] = useState(() => isoDate(new Date(Date.now() - 7 * 86400000)))
  const [histTo, setHistTo] = useState(() => isoDate(new Date()))

  // Управление участниками проекта (жёсткая привязка, только Admin)
  const [membersProject, setMembersProject] = useState(null)
  const [members, setMembers] = useState([])
  const [addMemberId, setAddMemberId] = useState('')
  const [addMemberRole, setAddMemberRole] = useState('Member')

  // Задачи (обзор по проектам)
  const [tasksProjectId, setTasksProjectId] = useState('')
  const [projectTasks, setProjectTasks] = useState([])

  // Расширенный PDF-экспорт (только Admin)
  const [showPdf, setShowPdf] = useState(false)
  const [pdfFrom, setPdfFrom] = useState(() => isoDate(new Date(Date.now() - 30 * 86400000)))
  const [pdfTo, setPdfTo] = useState(() => isoDate(new Date()))
  const [pdfUserIds, setPdfUserIds] = useState([])
  const [pdfProjectIds, setPdfProjectIds] = useState([])
  const [exporting, setExporting] = useState(false)

  useEffect(() => {
    loadUsers()
    loadAuditLogs()
    loadProjects()
  }, [])

  // Историю грузим лениво — при переходе на вкладку, чтобы не тянуть
  // все записи при каждом открытии админки.
  useEffect(() => {
    if (tab === 'history') loadEvents()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tab, histUserId])

  async function loadUsers() {
    try { setUsers(await api.getUsers() || []) } catch (e) { setError(e.message) }
  }
  async function loadAuditLogs() {
    try {
      const data = await api.getAuditLogs(1, 100)
      setAuditLogs(data.items || [])
    } catch (e) { setError(e.message) }
  }
  async function loadProjects() {
    try { setProjects(await api.getProjects() || []) } catch (e) { setError(e.message) }
  }
  async function loadEvents() {
    try {
      const qs = histUserId ? `?userId=${histUserId}` : ''
      setEvents(await api.getEvents(qs) || [])
    } catch (e) { setError(e.message) }
  }

  const handleCreateUser = async (e) => {
    e.preventDefault()
    try {
      await api.createUser(newUser)
      setNewUser({ email: '', password: '', fullName: '', role: 'Employee' })
      await loadUsers()
      await loadAuditLogs()
    } catch (err) { setError(err.message) }
  }

  const handleToggleBlock = async (u) => {
    // Сервер отвечает 400 «Cannot block your own account», но лучше не слать запрос.
    if (u.isBlocked === false && u.id === user?.id) {
      setError('Нельзя заблокировать собственную учётную запись')
      return
    }
    try {
      if (u.isBlocked) await api.unblockUser(u.id)
      else await api.blockUser(u.id)
      await loadUsers()
      await loadAuditLogs()
    } catch (err) { setError(err.message) }
  }

  const handleDeleteUser = async (u) => {
    if (!confirm(`Удалить пользователя ${u.email}?`)) return
    try {
      await api.deleteUser(u.id)
      await loadUsers()
      await loadAuditLogs()
    } catch (err) { setError(err.message) }
  }

  const startEditUser = (u) => {
    setError('')
    setEditUser({ id: u.id, email: u.email, fullName: u.fullName || '', role: u.role, isBlocked: u.isBlocked })
  }

  const handleUpdateUser = async (e) => {
    e.preventDefault()
    try {
      await api.updateUser(editUser.id, {
        fullName: editUser.fullName,
        role: editUser.role,
        isBlocked: editUser.isBlocked
      })
      setEditUser(null)
      await loadUsers()
      await loadAuditLogs()
    } catch (err) { setError(err.message) }
  }

  const handleCreateProject = async (e) => {
    e.preventDefault()
    try {
      await api.createProject(newProject)
      setNewProject({ name: '', description: '' })
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  const startEditProject = (p) => {
    setError('')
    setEditProject({ id: p.id, name: p.name, description: p.description || '' })
  }

  const handleUpdateProject = async (e) => {
    e.preventDefault()
    try {
      await api.updateProject(editProject.id, {
        name: editProject.name,
        description: editProject.description
      })
      setEditProject(null)
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  const askDeleteProject = (p) => {
    setError('')
    setDeleteProjectConfirm(p)
  }

  const handleDeleteProject = async () => {
    if (!deleteProjectConfirm) return
    try {
      await api.deleteProject(deleteProjectConfirm.id)
      setDeleteProjectConfirm(null)
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  // ---------- Участники проекта ----------

  async function openMembers(p) {
    setError('')
    setAddMemberId('')
    setAddMemberRole('Member')
    setMembersProject(p)
    try {
      setMembers(await api.getProjectMembers(p.id) || [])
    } catch (err) { setError(err.message); setMembers([]) }
  }

  const closeMembers = () => {
    setMembersProject(null)
    setMembers([])
    setAddMemberId('')
    setAddMemberRole('Member')
  }

  const handleAddMember = async () => {
    if (!addMemberId || !membersProject) return
    try {
      await api.addProjectMember(membersProject.id, addMemberId, addMemberRole)
      setAddMemberId('')
      setMembers(await api.getProjectMembers(membersProject.id) || [])
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  const handleChangeMemberRole = async (member, projectRole) => {
    if (!membersProject) return
    try {
      await api.updateProjectMember(membersProject.id, member.userId, projectRole)
      setMembers(await api.getProjectMembers(membersProject.id) || [])
    } catch (err) { setError(err.message) }
  }

  async function loadProjectTasks(projectId) {
    setTasksProjectId(projectId)
    if (!projectId) { setProjectTasks([]); return }
    try {
      setProjectTasks(await api.getProjectTasks(projectId) || [])
    } catch (err) { setError(err.message); setProjectTasks([]) }
  }

  const handleRemoveMember = async (userId) => {
    if (!membersProject) return
    try {
      await api.removeProjectMember(membersProject.id, userId)
      setMembers(await api.getProjectMembers(membersProject.id) || [])
      await loadProjects()
    } catch (err) { setError(err.message) }
  }

  // ---------- История записей ----------

  const historyEvents = events
    .filter(ev => {
      const d = ev.timestamp?.slice(0, 10)
      return d && d >= histFrom && d <= histTo
    })
    .sort((a, b) => new Date(b.timestamp) - new Date(a.timestamp))

  // ---------- PDF-экспорт (Admin) ----------

  function toggleInArray(arr, setArr, id) {
    setArr(arr.includes(id) ? arr.filter(x => x !== id) : [...arr, id])
  }

  const handleExportPdf = async () => {
    setExporting(true)
    setError('')
    try {
      await api.exportPdfAdmin({
        from: new Date(`${pdfFrom}T00:00:00`).toISOString(),
        to: new Date(`${pdfTo}T23:59:59`).toISOString(),
        userIds: pdfUserIds,
        projectIds: pdfProjectIds
      })
      setShowPdf(false)
    } catch (err) { setError(err.message) }
    finally { setExporting(false) }
  }

  return (
    <div className="admin-view">
      <div className="tabs">
        <button className={`tab ${tab === 'users' ? 'active' : ''}`} onClick={() => setTab('users')}>Пользователи</button>
        <button className={`tab ${tab === 'projects' ? 'active' : ''}`} onClick={() => setTab('projects')}>Проекты</button>
        <button className={`tab ${tab === 'tasks' ? 'active' : ''}`} onClick={() => setTab('tasks')}>Задачи</button>
        <button className={`tab ${tab === 'history' ? 'active' : ''}`} onClick={() => setTab('history')}>Записи</button>
        <button className={`tab ${tab === 'audit' ? 'active' : ''}`} onClick={() => setTab('audit')}>Аудит</button>
      </div>

      {error && <div className="error-box">{error}</div>}

      {tab === 'users' && (
        <div className="card">
          <h2>Управление пользователями</h2>
          <form className="inline-form" onSubmit={handleCreateUser}>
            <input
              type="email" placeholder="Email" required
              value={newUser.email}
              onChange={e => setNewUser({ ...newUser, email: e.target.value })}
            />
            <input
              type="password" placeholder="Пароль" required
              value={newUser.password}
              onChange={e => setNewUser({ ...newUser, password: e.target.value })}
            />
            <input
              type="text" placeholder="ФИО"
              value={newUser.fullName}
              onChange={e => setNewUser({ ...newUser, fullName: e.target.value })}
            />
            <select
              value={newUser.role}
              onChange={e => setNewUser({ ...newUser, role: e.target.value })}
            >
              {ROLES.map(r => <option key={r.value} value={r.value}>{r.label}</option>)}
            </select>
            <button type="submit" className="btn btn-primary">Добавить</button>
          </form>

          <table className="table">
            <thead>
              <tr>
                <th>Email</th>
                <th>ФИО</th>
                <th>Роль</th>
                <th>Статус</th>
                <th>Действия</th>
              </tr>
            </thead>
            <tbody>
              {users.map(u => (
                <tr key={u.id}>
                  <td>{u.email}</td>
                  <td>{u.fullName || '—'}</td>
                  <td><span className="role-badge">{u.role}</span></td>
                  <td>{u.isBlocked ? <span className="badge-danger">Заблокирован</span> : <span className="badge-ok">Активен</span>}</td>
                  <td>
                    <button className="btn btn-small" onClick={() => startEditUser(u)}>Редактировать</button>
                    <button className="btn btn-small" onClick={() => handleToggleBlock(u)}>
                      {u.isBlocked ? 'Разблокировать' : 'Заблокировать'}
                    </button>
                    <button className="btn btn-small btn-danger" onClick={() => handleDeleteUser(u)}>Удалить</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {tab === 'projects' && (
          <div className="card">
            <h2>Проекты</h2>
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
              <button type="submit" className="btn btn-primary">Создать</button>
            </form>

            <table className="table">
              <thead>
                <tr>
                  <th>Название</th>
                  <th>Описание</th>
                  <th>Участников</th>
                  <th>Создан</th>
                  <th>Действия</th>
                </tr>
              </thead>
              <tbody>
                {projects.map(p => (
                  <tr key={p.id}>
                    <td>{p.name}</td>
                    <td>{p.description || '—'}</td>
                    <td>{p.memberCount ?? '—'}</td>
                    <td>{new Date(p.createdAt).toLocaleDateString('ru-RU')}</td>
                    <td>
                      <button className="btn btn-small" onClick={() => openMembers(p)}>Участники</button>
                      <button className="btn btn-small" onClick={() => startEditProject(p)}>Редактировать</button>
                      <button className="btn btn-small btn-danger" onClick={() => askDeleteProject(p)}>Удалить</button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

      {tab === 'tasks' && (
        <div className="card">
          <h2>Задачи проектов</h2>
          <div className="inline-form" style={{ marginBottom: 12 }}>
            <label>
              Проект:
              <select value={tasksProjectId} onChange={e => loadProjectTasks(e.target.value)}>
                <option value="">Выберите проект</option>
                {projects.map(p => (
                  <option key={p.id} value={p.id}>{p.name}</option>
                ))}
              </select>
            </label>
          </div>

          <table className="table">
            <thead>
              <tr>
                <th>Задача</th>
                <th>Исполнитель</th>
                <th>Срок</th>
                <th>Статус</th>
                <th>Время</th>
                <th>Подзадачи</th>
              </tr>
            </thead>
            <tbody>
              {projectTasks.length === 0 && (
                <tr><td colSpan="6" className="empty">Задач нет или проект не выбран</td></tr>
              )}
              {projectTasks.map(t => (
                <tr key={t.id}>
                  <td>
                    <b>{t.title}</b>
                    {t.description && <div className="project-desc">{t.description}</div>}
                  </td>
                  <td>{t.assigneeName || 'Общий пул'}</td>
                  <td>
                    {new Date(t.startDate).toLocaleDateString('ru-RU')} — {new Date(t.dueDate).toLocaleDateString('ru-RU')}
                  </td>
                  <td><span className="type-badge">{t.status}</span></td>
                  <td>{Math.round((t.trackedMinutes || 0) / 60 * 10) / 10} ч</td>
                  <td>{t.subtaskCount}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {tab === 'audit' && (
        <div className="card">
          <h2>Журнал аудита</h2>
          <table className="table">
            <thead>
              <tr>
                <th>Время</th>
                <th>Администратор</th>
                <th>Действие</th>
                <th>Цель</th>
                <th>Детали</th>
              </tr>
            </thead>
            <tbody>
              {auditLogs.length === 0 && <tr><td colSpan="5" className="empty">Нет записей</td></tr>}
              {auditLogs.map(l => (
                <tr key={l.id}>
                  <td>{new Date(l.timestamp).toLocaleString('ru-RU')}</td>
                  <td>{l.adminName || l.adminId}</td>
                  <td><span className="type-badge">{l.action}</span></td>
                  <td>{l.targetUserName || '—'}</td>
                  <td>{l.details || '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {tab === 'history' && (
        <div className="card">
          <h2>Записи команды</h2>
          <div className="inline-form" style={{ marginBottom: 12 }}>
            <label>
              Пользователь:
              <select value={histUserId} onChange={e => setHistUserId(e.target.value)} style={{ marginLeft: 4 }}>
                <option value="">Все</option>
                {users.map(u => <option key={u.id} value={u.id}>{u.fullName || u.email}</option>)}
              </select>
            </label>
            <label>
              С:
              <input type="date" value={histFrom} onChange={e => setHistFrom(e.target.value)} style={{ marginLeft: 4 }} />
            </label>
            <label>
              По:
              <input type="date" value={histTo} onChange={e => setHistTo(e.target.value)} style={{ marginLeft: 4 }} />
            </label>
            <button className="btn btn-small" onClick={() => loadEvents()}>Применить</button>
            <button className="btn btn-small btn-outline" onClick={() => {
              setPdfFrom(() => isoDate(new Date(Date.now() - 30 * 86400000)))
              setPdfTo(() => isoDate(new Date()))
              setPdfUserIds([])
              setPdfProjectIds([])
              setShowPdf(true)
            }}>📄 PDF-экспорт</button>
          </div>
          <table className="table">
            <thead>
              <tr>
                <th>Дата и время</th>
                <th>Пользователь</th>
                <th>Событие</th>
                <th>Проект</th>
                <th>Задача</th>
              </tr>
            </thead>
            <tbody>
              {historyEvents.length === 0 && <tr><td colSpan="5" className="empty">Нет записей</td></tr>}
              {historyEvents.map(ev => (
                <tr key={ev.id}>
                  <td>{new Date(ev.timestamp).toLocaleString('ru-RU')}</td>
                  <td>{ev.userName || '—'}</td>
                  <td><span className="type-badge">{TYPE_LABELS[ev.type] || ev.type}</span></td>
                  <td>{projects.find(p => p.id === ev.projectId)?.name || '—'}</td>
                  <td>{ev.taskTitle || '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <Modal isOpen={!!editUser} onClose={() => setEditUser(null)} title={`Редактирование: ${editUser?.email || ''}`}>
        {editUser && (
          <form className="edit-form" onSubmit={handleUpdateUser}>
            <div className="form-group">
              <label htmlFor="au-email">Email</label>
              <input id="au-email" type="text" value={editUser.email} disabled />
            </div>
            <div className="form-group">
              <label htmlFor="au-fio">ФИО</label>
              <input
                id="au-fio" type="text" placeholder="Фамилия Имя Отчество"
                value={editUser.fullName}
                onChange={e => setEditUser({ ...editUser, fullName: e.target.value })}
              />
            </div>
            <div className="form-group">
              <label htmlFor="au-role">Роль</label>
              <select
                id="au-role" value={editUser.role}
                onChange={e => setEditUser({ ...editUser, role: e.target.value })}
              >
                {ROLES.map(r => <option key={r.value} value={r.value}>{r.label}</option>)}
              </select>
            </div>
            <div className="form-group">
              <label htmlFor="au-block">
                <input
                  id="au-block" type="checkbox" checked={!!editUser.isBlocked}
                  disabled={editUser.id === user?.id}
                  title={editUser.id === user?.id ? 'Нельзя заблокировать собственную учётную запись' : undefined}
                  onChange={e => setEditUser({ ...editUser, isBlocked: e.target.checked })}
                />
                {' '}Заблокирован
              </label>
            </div>
            <div className="modal-actions">
              <button type="submit" className="btn btn-primary btn-small">Сохранить</button>
              <button type="button" className="btn btn-small" onClick={() => setEditUser(null)}>Отмена</button>
            </div>
          </form>
        )}
      </Modal>

      <Modal isOpen={!!editProject} onClose={() => setEditProject(null)} title="Редактирование проекта">
        {editProject && (
          <form className="edit-form" onSubmit={handleUpdateProject}>
            <div className="form-group">
              <label htmlFor="ap-name">Название</label>
              <input
                id="ap-name" type="text" required
                value={editProject.name}
                onChange={e => setEditProject({ ...editProject, name: e.target.value })}
              />
            </div>
            <div className="form-group">
              <label htmlFor="ap-desc">Описание</label>
              <input
                id="ap-desc" type="text"
                value={editProject.description}
                onChange={e => setEditProject({ ...editProject, description: e.target.value })}
              />
            </div>
            <div className="modal-actions">
              <button type="submit" className="btn btn-primary btn-small">Сохранить</button>
              <button type="button" className="btn btn-small" onClick={() => setEditProject(null)}>Отмена</button>
            </div>
          </form>
        )}
      </Modal>

      <Modal isOpen={!!deleteProjectConfirm} onClose={() => setDeleteProjectConfirm(null)} title="Удаление проекта">
        {deleteProjectConfirm && (
          <div>
            <p>
              Удалить проект «{deleteProjectConfirm.name}»? Если к нему привязаны рабочие
              записи, сервер не позволит удалить его — сначала перенесите записи.
            </p>
            <div className="modal-actions">
              <button type="button" className="btn btn-danger btn-small" onClick={handleDeleteProject}>Удалить</button>
              <button type="button" className="btn btn-small" onClick={() => setDeleteProjectConfirm(null)}>Отмена</button>
            </div>
          </div>
        )}
      </Modal>

      {/* Управление участниками проекта */}
      <Modal isOpen={!!membersProject} onClose={closeMembers} title={`Участники: ${membersProject?.name || ''}`}>
        {membersProject && (
          <div>
            <div className="inline-form" style={{ marginBottom: 12 }}>
              <select value={addMemberId} onChange={e => setAddMemberId(e.target.value)}>
                <option value="">Выберите пользователя</option>
                {users.map(u => <option key={u.id} value={u.id}>{u.fullName || u.email}</option>)}
              </select>
              <select value={addMemberRole} onChange={e => setAddMemberRole(e.target.value)}>
                {PROJECT_ROLES.map(r => <option key={r.value} value={r.value}>{r.label}</option>)}
              </select>
              <button className="btn btn-small btn-primary" onClick={handleAddMember} disabled={!addMemberId}>Добавить</button>
            </div>

            <table className="table">
              <thead>
                <tr><th>ФИО</th><th>Email</th><th>Роль в системе</th><th>Роль в проекте</th><th></th></tr>
              </thead>
              <tbody>
                {members.length === 0 && <tr><td colSpan="5" className="empty">Нет участников</td></tr>}
                {members.map(m => (
                  <tr key={m.userId}>
                    <td>{m.fullName || '—'}</td>
                    <td>{m.email}</td>
                    <td>{m.role}</td>
                    <td>
                      <select
                        value={m.projectRole || 'Member'}
                        onChange={e => handleChangeMemberRole(m, e.target.value)}
                      >
                        {PROJECT_ROLES.map(r => <option key={r.value} value={r.value}>{r.label}</option>)}
                      </select>
                    </td>
                    <td><button className="btn btn-small btn-danger" onClick={() => handleRemoveMember(m.userId)}>✕</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Modal>

      {/* Расширенный PDF-экспорт */}
      <Modal isOpen={showPdf} onClose={() => setShowPdf(false)} title="Сводный PDF-отчёт">
        <div>
          <div className="form-group">
            <label>С:</label>
            <input type="date" value={pdfFrom} onChange={e => setPdfFrom(e.target.value)} />
          </div>
          <div className="form-group">
            <label>По:</label>
            <input type="date" value={pdfTo} onChange={e => setPdfTo(e.target.value)} />
          </div>
          <div className="form-group">
            <label>Пользователи (оставьте пустым для всех):</label>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, marginTop: 4 }}>
              {users.map(u => (
                <label key={u.id} style={{ display: 'flex', alignItems: 'center', gap: 4, fontSize: 13 }}>
                  <input type="checkbox" checked={pdfUserIds.includes(u.id)} onChange={() => toggleInArray(pdfUserIds, setPdfUserIds, u.id)} />
                  {u.fullName || u.email}
                </label>
              ))}
            </div>
          </div>
          <div className="form-group">
            <label>Проекты (оставьте пустым для всех):</label>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, marginTop: 4 }}>
              {projects.map(p => (
                <label key={p.id} style={{ display: 'flex', alignItems: 'center', gap: 4, fontSize: 13 }}>
                  <input type="checkbox" checked={pdfProjectIds.includes(p.id)} onChange={() => toggleInArray(pdfProjectIds, setPdfProjectIds, p.id)} />
                  {p.name}
                </label>
              ))}
            </div>
          </div>
          <div className="modal-actions">
            <button className="btn btn-small" onClick={() => setShowPdf(false)}>Отмена</button>
            <button className="btn btn-small btn-primary" onClick={handleExportPdf} disabled={exporting}>
              {exporting ? 'Формирую...' : '📄 Экспорт PDF'}
            </button>
          </div>
        </div>
      </Modal>
    </div>
  )
}