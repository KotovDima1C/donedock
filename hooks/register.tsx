import type { Register } from 'claude-code'

import type { DoneEntry } from '../types'

// Мод — только датчик. Показывает список отдельная программа Windows
// (widget/): она читает то, что мод пишет в $.store.
const POLL_MS = 8000
const MAX_ENTRIES = 30
const LIST_TOOL = 'mcp__ccd_session_mgmt__list_sessions'

// $.store — один JSON на все сессии: так список общий для всех окон.
const STORE_ENTRIES = 'entries'
const STORE_DISMISSED = 'dismissed'
const STORE_RUNNING = 'running'

// Панель старых версий (0.1–0.2), если осталась открытой.
const OLD_PANE = 'donedock'

/** Строка из list_sessions — только то, что нам нужно. */
type SessionRow = {
  sessionId: string
  title?: string
  isArchived?: boolean
  isRunning?: boolean
  lastActivityAt?: string
  link?: string
}

function parseRows(text: string | undefined): SessionRow[] {
  if (!text) return []
  const from = text.indexOf('[')
  const to = text.lastIndexOf(']')
  if (from < 0 || to < from) return []
  const parsed: unknown = JSON.parse(text.slice(from, to + 1))
  return Array.isArray(parsed) ? (parsed as SessionRow[]) : []
}

export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    const started = await next(e)

    if ((await $.ui.panes()).some(p => p.id === OLD_PANE)) await $.ui.close({ id: OLD_PANE })

    let isPolling = false
    const poll = async () => {
      if (isPolling) return
      isPolling = true
      try {
        const res = await $.tool.call({ tool: LIST_TOOL, limit: 50 })
        if ('deny' in res && res.deny) return
        const rows = parseRows(res.text)

        const prev = (await $.store.get(STORE_RUNNING)) as Record<string, boolean> | undefined
        let entries = ((await $.store.get(STORE_ENTRIES)) as DoneEntry[] | undefined) ?? []
        const dismissed =
          ((await $.store.get(STORE_DISMISSED)) as Record<string, string> | undefined) ?? {}
        const running: Record<string, boolean> = { ...(prev ?? {}) }

        for (const row of rows) {
          const id = row.sessionId
          if (!id) continue
          if (row.isArchived) {
            entries = entries.filter(x => x.id !== id)
            delete running[id]
            continue
          }
          const isRunning = row.isRunning === true
          const finishedAt = row.lastActivityAt ?? new Date().toISOString()

          if (isRunning) {
            // Ты ответил в сессии — она снова работает, значит просмотрена.
            entries = entries.filter(x => x.id !== id)
          } else if (prev && prev[id] === true && dismissed[id] !== finishedAt) {
            // Была «в работе» и перестала — закончила, ждёт тебя.
            entries = [
              ...entries.filter(x => x.id !== id),
              { id, title: row.title || id, link: row.link ?? '', finishedAt },
            ]
          } else {
            // Обновить заголовок, если сессию переименовали.
            entries = entries.map(x => (x.id === id && row.title ? { ...x, title: row.title } : x))
          }
          running[id] = isRunning
        }

        await $.store.set(STORE_RUNNING, running)
        await $.store.set(STORE_ENTRIES, entries.slice(-MAX_ENTRIES))
      } catch {
        // Опрос не удался — попробуем на следующем тике.
      } finally {
        isPolling = false
      }
    }

    void poll()
    $.clock.every(POLL_MS, () => void poll())

    return started
  })
}
