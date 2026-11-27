# donedock

Виджет «Готово» для Claude Desktop (вкладка Code) на Windows: стопка карточек в правом нижнем углу экрана поверх всех окон. В ней сессии, которые закончили работу и которые ты ещё не посмотрел. Клик по карточке — сессия открывается в Claude.

Всплывающее уведомление «задача завершена» живёт пару секунд. donedock держит список, пока ты его не разберёшь.

## Из чего состоит

Две части:

1. **Мод Claude Code** (`.claude-plugin/`, `hooks/`, `types/`) — датчик. Каждые 8 с вызывает `mcp__ccd_session_mgmt__list_sessions` через `$.tool.call`. Сессия была «в работе» и перестала — пишет её в своё хранилище (`$.store`, файл `~/.claude/plugins/store/donedock_*.json`). Снова начала работать (ты ей ответил) — убирает.
2. **Окно-виджет** (`widget/`, C# / .NET 9, WinForms) — показывает список. Прозрачное окно (`UpdateLayeredWindow`), скругления и тень, поверх всех окон, не крадёт фокус, нет кнопки на панели задач. Значок в трее: скрыть, очистить, автозапуск, выход.

Почему так: в API модов есть `placement: "widget"`, но текущий Claude Desktop рисует панель мода только большой боковой панелью (проверено 2026-11-26, версии 0.1–0.2). Поэтому окно сделано отдельной программой.

## Как работает виджет

- Одна тёмная панель в правом нижнем углу: шапка «Готово» со счётчиком, кнопки «очистить» и «скрыть», под ней строки сессий — новые сверху.
- Видно до 4 строк. Если их больше, список крутится колесом мыши, справа тонкая полоска прокрутки, а край, за которым ещё есть строки, плавно растворяется.
- Клик по строке — строка уходит, сессия открывается по ссылке `claude://claude.ai/epitaxy/<id>`.
- Крестик на строке (при наведении) — убрать без перехода. «Очистить» — отметить просмотренными все.
- «Скрыть» — убрать панель, ничего не отмечая. Как только закончит работу ещё одна сессия, панель покажется снова. То же — пункт «Скрыть виджет» и левый клик по значку в трее.
- Пусто — окна нет.
- Своё «просмотрено» виджет хранит в `%LOCALAPPDATA%\donedock\dismissed.json`; в файл мода не пишет.
- Сессии, закончившие работу до запуска мода, в список не попадают: «непрочитано» приложение не отдаёт.

## Файлы

- `.claude-plugin/plugin.json` — манифест мода
- `hooks/register.tsx` — мод
- `types/index.d.ts` — контракт `$.state`
- `widget/` — окно: `Program.cs` (трей, автозапуск), `DockForm.cs` (отрисовка, клики), `Store.cs` (чтение файла мода)

## Запуск

Сборка и запуск виджета:

```powershell
dotnet build C:\AI\Projects\donedock\widget -c Release
```

```powershell
Start-Process C:\AI\Projects\donedock\widget\bin\Release\net9.0-windows\win-x64\donedock.exe
```

Посмотреть вид без окна: `donedock.exe --snapshot out.png [строка-под-мышью] [прокрутка-px]`. Папку с данными можно подменить переменной `DONEDOCK_STORE` — удобно для снимков с тестовым списком.

Мод: на время разработки — копия в `~/.claude/dev-mods/<id сессии>/donedock/` (подхватывается после каждого хода). Проверка:

```powershell
claude plugin validate C:\AI\Projects\donedock
```

## Установка (сделано 2026-11-27)

Мод — из локального marketplace, читается прямо из этой папки:

```powershell
claude plugin marketplace add C:\AI\Projects\donedock
```

```powershell
claude plugin install donedock@donedock
```

Новые сессии подхватывают мод при старте; уже открытые — после перезапуска.

Виджет — в `%LOCALAPPDATA%\Programs\donedock`, автозапуск через `HKCU\...\Run\donedock`. Обновить после правок:

```powershell
Get-Process donedock -ErrorAction SilentlyContinue | Stop-Process -Force; dotnet publish C:\AI\Projects\donedock\widget -c Release -o "$env:LOCALAPPDATA\Programs\donedock"; Start-Process "$env:LOCALAPPDATA\Programs\donedock\donedock.exe"
```
