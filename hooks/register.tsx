import type { Register } from 'claude-code'

import type { DoneEntry, LiveEntry, LiveState } from '../types'

// Мод — только датчик. Показывает список отдельная программа Windows
// (widget/): она читает то, что мод пишет в $.store.
const POLL_MS = 8000
const MAX_ENTRIES = 30
const LIST_TOOL = 'mcp__ccd_session_mgmt__list_sessions'

// $.store — один JSON на все сессии: так список общий для всех окон.
const STORE_ENTRIES = 'entries'
const STORE_DISMISSED = 'dismissed'
const STORE_RUNNING = 'running'
const STORE_SESSIONS = 'sessions'
const STORE_SESSIONS_AT = 'sessionsAt'
const SELF_TOOL = 'mcp__ccd_session_mgmt__get_session'

/** Сессию, которую больше никто не видит в списке, забыть через 10 минут. */
const FORGET_MS = 10 * 60 * 1000
const LIVE_STATES: ReadonlySet<string> = new Set<LiveState>(['working', 'needs_input', 'failed', 'unread'])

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
  /** отметка в боковой панели; нет, если окно приложения не может сказать */
  state?: string
}

/**
 * Отметка сессии. Если Claude её не дал — по-старому: работает → «в работе»,
 * закончила и ещё в списке «Готово» → «готово».
 */
function stateOf(row: SessionRow, done: DoneEntry[]): LiveState | null {
  if (row.state) return LIVE_STATES.has(row.state) ? (row.state as LiveState) : null
  if (row.isRunning) return 'working'
  return done.some(x => x.id === row.sessionId) ? 'unread' : null
}

/**
 * Новый список «sessions». Несколько сессий с модом пишут в одно хранилище,
 * поэтому отметку, которая не поменялась, не трогаем: её `since` — ключ
 * «просмотрено» у виджета.
 */
function liveEntries(rows: SessionRow[], prev: LiveEntry[], done: DoneEntry[], isComplete: boolean): LiveEntry[] {
  const now = new Date()
  const nowIso = now.toISOString()
  const byId = new Map(prev.map(x => [x.id, x]))
  const seen = new Set<string>()
  const out: LiveEntry[] = []
  for (const row of rows) {
    const id = row.sessionId
    if (!id) continue
    seen.add(id)
    const state = row.isArchived ? null : stateOf(row, done)
    if (!state) continue
    const old = byId.get(id)
    const since = old && old.state === state ? old.since : (row.lastActivityAt ?? nowIso)
    out.push({ id, title: row.title || id, link: row.link ?? '', state, since, seenAt: nowIso })
  }
  // Сессии, которых нет в этом опросе. Если опрос полный (есть и своя сессия) —
  // их больше нет в списке. Иначе это может быть своя сессия: держим, пока не устареет.
  if (!isComplete)
    for (const old of prev)
      if (!seen.has(old.id) && now.getTime() - Date.parse(old.seenAt) < FORGET_MS) out.push(old)
  return out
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

    // list_sessions не отдаёт ту сессию, в которой работает мод, — её берём отдельно.
    const selfRow = async (): Promise<SessionRow | null> => {
      try {
        const res = await $.tool.call({ tool: SELF_TOOL, session_id: 'self' })
        if ('deny' in res && res.deny) return null
        const text = res.text ?? ''
        const from = text.indexOf('{')
        const to = text.lastIndexOf('}')
        if (from < 0 || to < from) return null
        const row = JSON.parse(text.slice(from, to + 1)) as SessionRow
        return row.sessionId ? row : null
      } catch {
        return null
      }
    }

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

        // 0.5+: отметки сессий как в боковой панели Claude.
        const self = await selfRow()
        const all = self ? [...rows.filter(r => r.sessionId !== self.sessionId), self] : rows
        const prevLive = ((await $.store.get(STORE_SESSIONS)) as LiveEntry[] | undefined) ?? []
        await $.store.set(STORE_SESSIONS, liveEntries(all, prevLive, entries, !!self))
        await $.store.set(STORE_SESSIONS_AT, new Date().toISOString())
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
