/** Сессия, которая закончила работу и ждёт, пока её посмотрят. Так её пишет мод в $.store («entries»), так её читает виджет. */
export type DoneEntry = {
  /** id сессии в приложении: `local_…` */
  id: string
  title: string
  /** `claude://…` — открывает сессию в приложении */
  link: string
  /** когда закончила: `lastActivityAt` из списка сессий, ISO */
  finishedAt: string
}

/**
 * Отметка сессии в боковой панели Claude — поле `state` из list_sessions.
 * `idle` (просмотрена, ничего не происходит) мод не пишет.
 */
export type LiveState = 'working' | 'needs_input' | 'failed' | 'unread'

/** Сессия с отметкой: так мод пишет её в $.store («sessions»), так её читает виджет (0.5+). */
export type LiveEntry = {
  id: string
  title: string
  link: string
  state: LiveState
  /** с какого момента у сессии эта отметка, ISO: по нему виджет сортирует и помнит «просмотрено» */
  since: string
  /** когда мод последний раз видел сессию в списке, ISO */
  seenAt: string
}
