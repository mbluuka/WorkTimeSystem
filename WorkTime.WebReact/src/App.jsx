import React, { useEffect, useState } from 'react'
import Login from './components/Login'
import Dashboard from './components/Dashboard'
import ManagerView from './components/ManagerView'
import AdminView from './components/AdminView'
import { getCurrentUser, isAuthenticated, onUnauthorized, setToken, setCurrentUser } from './api'

export default function App() {
  const [authed, setAuthed] = useState(isAuthenticated())
  const [user, setUser] = useState(getCurrentUser())

  // Истёкший/устаревший токен (например, после пересборки сервера) не должен
  // оставлять пользователя на пустом экране — возвращаем его на форму входа.
  useEffect(() => onUnauthorized(() => {
    setUser(null)
    setAuthed(false)
  }), [])

  const handleLogin = () => {
    setUser(getCurrentUser())
    setAuthed(true)
  }

  const handleLogout = () => {
    setToken('')
    setCurrentUser(null)
    setUser(null)
    setAuthed(false)
  }

  if (!authed || !user) {
    return <Login onLogin={handleLogin} />
  }

  // Director — суперпользователь: видит и админку, и управление проектами/задачами.
  const isDirector = user.role === 'Director'
  const isAdmin = user.role === 'Admin' || isDirector
  const isManager = user.role === 'Manager' || isDirector

  return (
    <div className="app">
      <Dashboard onLogout={handleLogout} />

      {isManager && (
        <div className="container">
          <ManagerView user={user} />
        </div>
      )}

      {isAdmin && (
        <div className="container">
          <AdminView user={user} />
        </div>
      )}
    </div>
  )
}
