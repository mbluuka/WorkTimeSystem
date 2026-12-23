import React, { useEffect, useRef, useState } from 'react'

export default function ScrollableTable({ children }) {
  const viewportRef = useRef(null)
  const tableRef = useRef(null)
  const [scroll, setScroll] = useState({ position: 0, maximum: 0 })

  function updateScroll() {
    const viewport = viewportRef.current
    if (!viewport) return
    const maximum = Math.max(0, viewport.scrollWidth - viewport.clientWidth)
    setScroll({
      position: Math.min(maximum, Math.max(0, viewport.scrollLeft)),
      maximum
    })
  }

  useEffect(() => {
    const viewport = viewportRef.current
    const table = tableRef.current
    if (!viewport || !table) return

    updateScroll()
    window.addEventListener('resize', updateScroll)
    const observer = typeof ResizeObserver === 'function' ? new ResizeObserver(updateScroll) : null
    observer?.observe(viewport)
    observer?.observe(table)
    return () => {
      observer?.disconnect()
      window.removeEventListener('resize', updateScroll)
    }
  }, [])

  return (
    <div className="table-scroll">
      {scroll.maximum > 0 && (
        <input
          className="table-scrollbar"
          type="range"
          min="0"
          max={scroll.maximum}
          value={scroll.position}
          step="any"
          aria-label="Горизонтальная прокрутка таблицы"
          onChange={event => {
            viewportRef.current.scrollLeft = Number(event.target.value)
            updateScroll()
          }}
        />
      )}
      <div
        ref={viewportRef}
        className="table-scroll-viewport"
        tabIndex={0}
        role="region"
        aria-label="Таблица с горизонтальной прокруткой"
        onScroll={updateScroll}
      >
        <table ref={tableRef} className="table">
          {children}
        </table>
      </div>
    </div>
  )
}
