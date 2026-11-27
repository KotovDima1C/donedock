import { atom, read, update } from 'claude-code'
import type { Register } from 'claude-code'

import type { DockView, DoneEntry } from '../types'

const PANE = 'donedock'
const TITLE = 'Готово'
const POLL_MS = 8000
const MAX_ENTRIES = 30
const LIST_TOOL = 'mcp__ccd_session_mgmt__list_sessions'

// $.store — один JSON на все сессии: так список общий для всех окон.
const STORE_ENTRIES = 'entries'
const STORE_DISMISSED = 'dismissed'
const STORE_RUNNING = 'running'

const view = atom(
  { plugin: 'donedock', key: 'view' } as const,
  { entries: [], running: 0, error: '' } as DockView,
  { shape: 'view-1' },
)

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

function ago(iso: string, now: number): string {
  const min = Math.max(0, Math.round((now - Date.parse(iso)) / 60000))
  if (min < 1) return 'только что'
  if (min < 60) return `${min} мин`
  const h = Math.round(min / 60)
  if (h < 24) return `${h} ч`
  return `${Math.round(h / 24)} дн`
}

export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    const started = await next(e)

    await $.command.register({
      name: 'donedock',
      description: 'Открыть панель «Готово» — завершённые сессии, которые ждут тебя',
    })
    // Сам виджет — отдельная программа Windows (widget/), она читает $.store.
    // Мод панель не открывает; если старая версия оставила её — закрыть.
    if ((await $.ui.panes()).some(p => p.id === PANE)) await $.ui.close({ id: PANE })

    const platform = (await $.session.info()).platform

    const openLink = async (link: string) => {
      const argv =
        platform === 'windows'
          ? ['rundll32.exe', 'url.dll,FileProtocolHandler', link]
          : platform === 'macos'
            ? ['open', link]
            : ['xdg-open', link]
      await $.process.run(argv, { timeoutMs: 10000 })
    }

    let isPolling = false
    const poll = async () => {
      if (isPolling) return
      isPolling = true
      try {
        const res = await $.tool.call({ tool: LIST_TOOL, limit: 50 })
        if ('deny' in res && res.deny) throw new Error(res.deny)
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

        entries = entries.slice(-MAX_ENTRIES)
        await $.store.set(STORE_RUNNING, running)
        await $.store.set(STORE_ENTRIES, entries)

        const runningNow = rows.filter(r => r.isRunning && !r.isArchived).length
        await update($, view, () => ({ entries, running: runningNow, error: '' }))
      } catch (err) {
        const message = err instanceof Error ? err.message : String(err)
        await update($, view, v => ({ ...v, error: message.slice(0, 200) }))
      } finally {
        isPolling = false
      }
    }

    const dismiss = async (ids: string[]) => {
      const entries = ((await $.store.get(STORE_ENTRIES)) as DoneEntry[] | undefined) ?? []
      const dismissed =
        ((await $.store.get(STORE_DISMISSED)) as Record<string, string> | undefined) ?? {}
      for (const x of entries) if (ids.includes(x.id)) dismissed[x.id] = x.finishedAt
      const left = entries.filter(x => !ids.includes(x.id))
      await $.store.set(STORE_ENTRIES, left)
      await $.store.set(STORE_DISMISSED, dismissed)
      await update($, view, v => ({ ...v, entries: left }))
    }

    handlers = {
      open: async (entry: DoneEntry) => {
        await dismiss([entry.id])
        if (entry.link) await openLink(entry.link)
      },
      dismiss,
    }

    void poll()
    $.clock.every(POLL_MS, () => void poll())

    return started
  })

  on('command.run', { command: 'donedock' }, async $ => {
    await $.ui.open({ id: PANE, title: TITLE })
    return { text: 'Панель «Готово» открыта.' }
  })

  on('ui.render', { component: 'Pane', requestId: PANE }, async ($, e) => {
    const { Box, Text, Button } = $.ui.resolve(e)
    const v = await read($, view)
    const now = Date.now()
    const isWidget = e.props.placement === 'widget'
    lastPlacement = e.props.placement

    if (isWidget) {
      const shown = v.entries.slice(-5)
      return (
        <Box flexDirection="column">
          {v.entries.length > shown.length && (
            <Text dimColor>ещё {v.entries.length - shown.length}…</Text>
          )}
          {shown.map(entry => (
            <Button key={entry.id} plain onPress={() => handlers?.open(entry)}>
              {short(entry.title)} <Text dimColor>{ago(entry.finishedAt, now)}</Text>
            </Button>
          ))}
          {v.entries.length === 0 && (
            <Text dimColor>
              Всё просмотрено{v.running ? ` · в работе ${v.running}` : ''}
            </Text>
          )}
        </Box>
      )
    }

    const shown = v.entries
    const hidden = 0

    return (
      <Box flexDirection="column">
        <Text>
          <Text bold>
            {v.entries.length ? `Готово: ${v.entries.length}` : 'Всё просмотрено'}
          </Text>
          <Text dimColor>{v.running ? `  · в работе: ${v.running}` : ''}</Text>
        </Text>
        {hidden > 0 && <Text dimColor>…и ещё {hidden}</Text>}
        {/* Новые снизу, у угла: список растёт вверх. */}
        {shown.map(entry => (
          <Button key={entry.id} plain onPress={() => handlers?.open(entry)}>
            ✓ {entry.title} <Text dimColor>{ago(entry.finishedAt, now)}</Text>
          </Button>
        ))}
        {!isWidget && v.entries.length > 1 && (
          <Button key="clear-all" onPress={() => handlers?.dismiss(v.entries.map(x => x.id))}>
            Отметить все просмотренными
          </Button>
        )}
        {v.error && <Text dimColor>Ошибка опроса: {v.error}</Text>}
      </Box>
    )
  })
}

/** Где приложение посадило панель при последней отрисовке. */
let lastPlacement: string | undefined

function short(title: string): string {
  return title.length > 32 ? title.slice(0, 31) + '…' : title
}

/** Обработчики живут в замыкании session.start (там $ с платформой). */
let handlers:
  | { open: (entry: DoneEntry) => Promise<void>; dismiss: (ids: string[]) => Promise<void> }
  | undefined
