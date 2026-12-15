import React, { useState } from 'react'

// Выпадающий список с множественным выбором: используется и для участников
// задачи, и для состава проекта.
export default function MultiSelect({
  options,
  selected,
  onChange,
  currentUserId,
  emptyHint,
  lockedIds = [],
  lockedHint
}) {
  const [open, setOpen] = useState(false)

  function toggle(userId) {
    if (lockedIds.includes(userId)) return
    onChange(selected.includes(userId)
      ? selected.filter(id => id !== userId)
      : [...selected, userId])
  }

  const summary = selected.length === 0
    ? 'Не выбрано'
    : selected.map(id => options.find(o => o.userId === id)?.label || id).join(', ')

  return (
    <div className="multi-select">
      <button
        type="button"
        className="multi-select-toggle"
        onClick={() => setOpen(v => !v)}
      >
        <span className="multi-select-summary">{summary}</span>
        <span className="multi-select-arrow">{open ? '▲' : '▼'}</span>
      </button>

      {open && (
        <div className="multi-select-dropdown">
          {options.length === 0 && <div className="multi-select-empty">{emptyHint}</div>}
          {options.map(o => (
            <label
              key={o.userId}
              className={`multi-select-option${lockedIds.includes(o.userId) ? ' is-locked' : ''}`}
            >
              <input
                type="checkbox"
                checked={selected.includes(o.userId)}
                disabled={lockedIds.includes(o.userId)}
                onChange={() => toggle(o.userId)}
              />
              <span>
                {o.label}
                {o.userId === currentUserId && ' (я)'}
                {lockedIds.includes(o.userId) && lockedHint && ` — ${lockedHint}`}
              </span>
            </label>
          ))}
        </div>
      )}
    </div>
  )
}
