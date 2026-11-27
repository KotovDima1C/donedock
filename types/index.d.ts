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
