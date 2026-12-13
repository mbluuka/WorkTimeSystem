import React, { useState } from 'react'
import Login from './components/Login'
import Dashboard from './components/Dashboard'
import ManagerView from './components/ManagerView'
import AdminView from './components/AdminView'
import { getCurrentUser, isAuthenticated, setToken, setCurrentUser } from './api'

export default function App() {
  const [authed, setAuthed] = useState(isAuthenticated())
  const user = getCurrentUser()

  const handleLogin = () => setAuthed(true)

  const handleLogout = () => {
    setToken('')
    setCurrentUser(null)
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
