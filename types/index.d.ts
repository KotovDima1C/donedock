/** Сессия, которая закончила работу и ждёт, пока её посмотрят. */
export type DoneEntry = {
  /** id сессии в приложении: `local_…` */
  id: string
  title: string
  /** `claude://…` — открывает сессию в приложении */
  link: string
  /** когда закончила: `lastActivityAt` из списка сессий, ISO */
  finishedAt: string
}

/** Что панель рисует: общий список из хранилища плюс сводка опроса. */
export type DockView = {
  entries: DoneEntry[]
  running: number
  /** последняя ошибка опроса, пусто — всё хорошо */
  error: string
}

declare module 'claude-code' {
  interface PluginState {
    donedock: { view: Shaped<DockView> }
  }
}
