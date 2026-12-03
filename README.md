<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/icon-dark.svg">
    <img src="docs/icon.svg" width="112" alt="donedock">
  </picture>
</p>

<h1 align="center">donedock</h1>

<p align="center">
<a href="https://t.me/top_1c"><img alt="1С Заметки" src="https://img.shields.io/badge/dynamic/regex?url=https%3A%2F%2Ft.me%2Ftop_1c&search=tgme_page_extra%22%3E(%5B%5Cd%20%5D%2B)%20subscribers&replace=%241&label=1%D0%A1%20%D0%97%D0%B0%D0%BC%D0%B5%D1%82%D0%BA%D0%B8&logo=telegram&color=26A5E4&style=badge"></a>
<a href="https://github.com/KotovDima1C/donedock/releases/latest"><img alt="Last release" src="https://img.shields.io/github/v/release/KotovDima1C/donedock?include_prereleases&label=last%20release&style=badge"></a>
<a href="https://github.com/KotovDima1C/donedock/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/KotovDima1C/donedock/total?style=badge"></a>
<a href="https://github.com/KotovDima1C/donedock/blob/main/LICENSE"><img alt="License" src="https://img.shields.io/github/license/KotovDima1C/donedock?style=badge"></a>
<a href="https://kotov.top"><img alt="kotov.top" src="https://img.shields.io/badge/%D1%81%D0%B0%D0%B9%D1%82-kotov.top-blueviolet?style=badge"></a>
</p>

<p align="center">
  <b>Виджет «Готово» для Claude Desktop на Windows — закончившие сессии ждут в углу экрана.</b><br>
  Щелчок по строке — и вы в нужной сессии. Список держится, пока вы сами его не разберёте.
</p>

<p align="center">
  <a href="https://github.com/KotovDima1C/donedock/releases/latest/download/donedock-win-x64.zip"><b>⬇ Скачать для Windows</b></a>
  &nbsp;·&nbsp;
  <a href="https://kotovdima1c.github.io/donedock/">Страница проекта</a>
</p>

![donedock — панель «Готово» в углу экрана](docs/og.png)

Виджет «Готово» для Claude Desktop (вкладка Code) на Windows: стопка карточек в правом нижнем углу экрана поверх всех окон. В ней сессии, которые работают, ждут твоего ответа, упали или закончили и ещё не просмотрены — с теми же отметками, что в боковой панели Claude. Клик по карточке — сессия открывается в Claude.

Всплывающее уведомление «задача завершена» живёт пару секунд. donedock держит список, пока ты его не разберёшь.

## Из чего состоит

Две части:

1. **Мод Claude Code** (`.claude-plugin/`, `hooks/`, `types/`) — датчик. Каждые 8 с вызывает `mcp__ccd_session_mgmt__list_sessions` (и `get_session` для своей сессии — в списке её нет) через `$.tool.call`. Берёт поле `state` — отметку сессии в боковой панели Claude: `working`, `needs_input`, `failed`, `unread` (`idle` не пишет) — и кладёт список в своё хранилище (`$.store`, ключ `sessions`, файл `~/.claude/plugins/store/donedock_*.json`). У каждой отметки `since` — с какого момента она стоит. Если Claude отметку не дал — по-старому: работает → `working`, была в работе и перестала → `unread`. Для виджетов до 0.5 пишет и старый ключ `entries`.
2. **Окно-виджет** (`widget/`, C# / .NET 9, WinForms) — показывает список. Прозрачное окно (`UpdateLayeredWindow`), скругления и тень, поверх всех окон, не крадёт фокус, нет кнопки на панели задач. Значок в трее: скрыть, очистить, автозапуск, выход.

Почему так: в API модов есть `placement: "widget"`, но текущий Claude Desktop рисует панель мода только большой боковой панелью (проверено 2026-11-26, версии 0.1–0.2). Поэтому окно сделано отдельной программой.

## Как работает виджет

- Одна тёмная панель в правом нижнем углу: шапка «Сессии» со счётчиком, кнопки «очистить» и «скрыть», под ней строки сессий — по времени последней смены отметки, новые сверху.
- Слева в строке — отметка, цвета приглушённые:
  - серая точка медленно «дышит» (вдох-выдох за 2,8 с) — сессия работает, под названием «работает N мин»;
  - жёлтая точка — ждёт твоего ответа (разрешение или вопрос);
  - красная точка — упала с ошибкой;
  - значок donedock (кружок с галочкой) — закончила, ты ещё не открыл.
- Пульс рисуется поверх готового кадра, 12 кадров в секунду и только пока есть работающая сессия: около 2 % одного ядра.
- Пока хоть одна сессия работает, панель видна. Ты ответил в сессии — она снова работает и поднимается наверх.
- Видно до 4 строк. Если их больше, список крутится колесом мыши, справа тонкая полоска прокрутки, а край, за которым ещё есть строки, плавно растворяется.
- Клик по строке — строка уходит, сессия открывается по ссылке `claude://claude.ai/epitaxy/<id>`.
- Крестик на строке (при наведении) — убрать без перехода. «Очистить» — отметить просмотренными все.
- «Скрыть» — убрать панель, ничего не отмечая. Как только закончит работу ещё одна сессия, панель покажется снова. То же — пункт «Скрыть виджет» и левый клик по значку в трее.
- Кнопка ◐ перед «очистить» (при наведении — подсказка «Прозрачность виджета») — над панелью всплывает вертикальный ползунок прозрачности всего виджета (20–100 %, по умолчанию 100). Тянуть мышью или крутить колесом над ползунком или кнопкой. Ползунок прячется при клике мимо или через секунду после ухода мыши. Значение хранится в `%LOCALAPPDATA%\donedock\settings.json`.
- Пусто — окна нет. Мод не писал больше минуты (Claude закрыт) — строки «работает» пропадают.
- Своё «просмотрено» виджет хранит в `%LOCALAPPDATA%\donedock\dismissed.json`; в файл мода не пишет.
- Клик по «готово» и «ошибке» убирает строку и открывает сессию. Клик по работающей или ждущей — только открывает: строка уйдёт, когда Claude сменит отметку. Крестик убирает любую строку до смены отметки; «очистить» — все «готово» и «ошибки».

## Зависимости

- **Мод:** без npm-пакетов. Нужен Claude Desktop (вкладка Code): только там есть инструмент `mcp__ccd_session_mgmt__list_sessions` и ссылки `claude://`.
- **Виджет:** без NuGet-пакетов, только стандартные .NET 9 + WinForms + WinAPI (`UpdateLayeredWindow`). Для себя собирается без среды (нужен .NET 9 Desktop Runtime); релиз — один exe ~48 МБ со средой внутри (`release.ps1`), пользователю ничего ставить не нужно.
- **Связь мода и виджета** — файл `~/.claude/plugins/store/donedock_*.json`. Это внутреннее устройство `$.store`, а не публичный API: если Claude поменяет место хранения, виджет перестанет видеть список.

## Файлы

- `.claude-plugin/plugin.json` — манифест мода
- `hooks/register.tsx` — мод
- `types/index.d.ts` — контракт `$.state`
- `widget/` — окно: `Program.cs` (трей, автозапуск), `DockForm.cs` (отрисовка, клики, прозрачность), `Store.cs` (чтение файла мода)
- `docs/index.html` — страница проекта для GitHub Pages: описание, установка, кнопка «Скачать» и живой пример виджета в углу. Кнопка ведёт на `releases/latest/download/donedock-win-x64.zip` — заработает, когда появится репозиторий и релиз.
- `tools/og/` — баннер превью ссылки (Telegram, VK): `og.html` 1200×630, `render.ps1` рисует его через Edge в `docs/og.png`
- `release.ps1` — архив релиза в `dist/`; `docs/release-readme.txt` — README внутри архива
- `LICENSE` — MIT

## Запуск

Сборка и запуск виджета:

```powershell
dotnet build C:\AI\Projects\donedock\widget -c Release
```

```powershell
Start-Process C:\AI\Projects\donedock\widget\bin\Release\net9.0-windows\win-x64\donedock.exe
```

Посмотреть вид без окна: `donedock.exe --snapshot out.png [строка-под-мышью] [прокрутка-px] [slider|tip]`. Папку с данными можно подменить переменной `DONEDOCK_STORE` — удобно для снимков с тестовым списком.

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

## Релиз

```powershell
powershell -ExecutionPolicy Bypass -File C:\AI\Projects\donedockelease.ps1
```

Затем `gh release create v<версия>` с обоими архивами из `dist/`: с версией в имени и `donedock-win-x64.zip` — на него ведёт кнопка «Скачать» на сайте.
