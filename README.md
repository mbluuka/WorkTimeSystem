# Распределённая система учёта рабочего времени

Local-first система учёта рабочего времени с офлайн-синхронизацией, поддержкой ролевой модели и кроссплатформенными клиентами.

## Архитектура

```
┌─────────────────────────────────────────────────┐
│                   Сервер (C#/.NET 8)             │
│  ASP.NET Core Web API + PostgreSQL + EF Core    │
│  JWT-аутентификация, идемпотентность, SyncQueue │
└──────────────────┬──────────────────────────────┘
                   │
     ┌─────────────┼─────────────┬───────────┐
     │             │             │           │
     ▼             ▼             ▼           ▼
┌─────────┐  ┌──────────┐  ┌───────────┐  ┌──────────┐
│ React   │  │ Console  │  │  Desktop  │  │ Flutter  │
│ PWA     │  │ Client   │  │ (Avalonia)│  │ Mobile   │
│ (веб)   │  │ (C#)     │  │ (C#)      │  │ (Android)│
└─────────┘  └──────────┘  └───────────┘  └──────────┘
 IndexedDB     SQLite       SQLite         SQLite
   (локальное хранилище есть в каждом клиенте)
```

## Технологии

| Компонент | Технология |
|-----------|-----------|
| Сервер | C# / .NET 8 / ASP.NET Core |
| БД сервера | PostgreSQL 17 (через EF Core + Npgsql) |
| Аутентификация | JWT (BCrypt для хеширования паролей) |
| Веб-клиент | React 18 + Vite (PWA, IndexedDB) |
| Консольный клиент | C# / .NET 8 / SQLite (EF Core) |
| Десктопный клиент | C# / .NET 8 / Avalonia 11 + NativeWebView (Windows, Linux/RED OS) |
| Мобильный клиент | Dart / Flutter 3.50 + WebView (Android) |
| Экспорт PDF | QuestPDF |
| Экспорт XLSX | ClosedXML |
| Контейнеризация | Docker Compose (PostgreSQL + сервер + PWA) |

## Единый клиентский интерфейс

Основные окна **Web, Desktop и Mobile** используют один и тот же React-интерфейс из
`WorkTime.WebReact`. Браузер открывает его непосредственно, Avalonia и Flutter
показывают тот же интерфейс во встроенном WebView. Сборка React раздаётся
`WorkTime.Server` из `wwwroot` (Docker) или `WorkTime.WebReact/dist` (локальная разработка).
После обновления веб-сборки достаточно обновить страницу в приложении. Desktop и Android также содержат встроенную сборку WebReact, которая используется при подключении к серверу со старой ревизией интерфейса или при отсутствии связи. Перед сборкой Desktop или Android необходимо обновить WebReact/dist.

- **Desktop:** запустите `WorkTime.Desktop`, укажите адрес сервера (по умолчанию
  `http://localhost:8080`). На Windows используется WebView2; для Linux необходим
  WebKitGTK 4.1/GTK 3 или WPE WebKit.
- **Mobile:** запустите APK и укажите адрес сервера в меню «Адрес сервера».
  Для эмулятора Android — `http://10.0.2.2:8080`; для телефона — адрес компьютера
  с сервером в доступной сети.
- Для общей оболочки события хранит IndexedDB, статический интерфейс сохраняется
  в локальном кэше после первого подключения. Меню «Локальная очередь SQLite»
  позволяет открыть предыдущий нативный клиент и отправить ранее сохранённые записи.
  API одинаков для всех клиентов; события синхронизируются на сервере.

Для локальной разработки соберите актуальный интерфейс командой
`npm --prefix WorkTime.WebReact run build` перед запуском сервера.

## Ролевая модель

Учёт времени ведётся **по задачам проектов**, а не по личному времени сотрудника:
пользователь выбирает доступный проект → задачу → «Начать/Пауза/Продолжить/Завершить»,
а по ходу работы добавляет подзадачи с затраченным временем и описанием результата.

| Роль | Возможности |
|------|------------|
| **Employee** | Работа с задачами доступных проектов, подзадачи со временем, просмотр своих отчётов, экспорт XLSX своих записей. Видит **только те проекты, где он участник**. Редактирование и удаление записей **запрещено** (сервер отвечает 400, UI скрывает кнопки) |
| **Manager** | Все возможности Employee + создание проектов и задач, назначение участников и ответственных, просмотр команды, сводные отчёты (в т.ч. по задачам), экспорт XLSX любых записей, редактирование/удаление записей за последние 7 дней |
| **Admin** | Все возможности Manager + управление пользователями (CRUD, блокировка), редактирование записей за **любой** период, PDF-экспорт (своих и сводный по команде с фильтром), аудит-логи |
| **Director** | Суперпользователь: все права Admin **и** Manager без ограничений периода (видит Dashboard, панель руководителя и админку) |

### Проектные роли

Помимо глобальной роли пользователь имеет роль внутри проекта (`ProjectMember.ProjectRole`):

| Проектная роль | Возможности в проекте |
|----------------|-----------------------|
| **Member** | Видит проект и его задачи, выполняет назначенные/доступные задачи, ведёт подзадачи |
| **Responsible** | Всё, что Member + создание задач в проекте, назначение исполнителей, управление статусами и отчёты по задачам проекта |

Ответственный (Responsible) может сам выполнять задачи проекта, которые ему доступны.
Доступ проверяется статическим `Services/ProjectAccess.cs` на сервере и дублируется в UI.

### Задачи и подзадачи

- **ProjectTask** — задача проекта: название, описание, срок (`StartDate`/`DueDate`,
  число суток/месяцев задаёт создатель), статус (`New/InProgress/Paused/Done/Cancelled`),
  исполнитель (может быть не задан — тогда задача доступна всем участникам проекта).
- **TaskSubtask** — запись о работе над задачей: заголовок, текстовое описание
  выполненного, затраченные минуты, флажок завершения.
- **WorkEvent** получил необязательную ссылку `TaskId`; при её указании `ProjectId`
  подставляется автоматически, а сервер проверяет, что пользователь вправе
  отслеживать время по этой задаче.

### Поддержка задач во всех клиентах

Учёт времени по задачам реализован одинаково на всех платформах:

| Клиент | Что сделано |
|--------|-------------|
| **Web (React PWA)** | Выбор проекта → задачи, «Начать/Пауза/Продолжить/Завершить», модалка подзадач, колонка задачи в истории, вкладки «Проекты/Задачи/Отчёты/Сотрудники» у Manager/Director, роли с Director в AdminView |
| **Desktop (Windows / RED OS, Avalonia)** | Общий WebReact-интерфейс во встроенном WebView, выбор задач, таймер, подзадачи, роли, отчёты и журнал аудита; предыдущий клиент с SQLite доступен для отправки старой очереди |
| **Console (C#)** | Меню: выбор проекта и задачи, старт/пауза/завершение, список «Мои задачи», добавление подзадачи; `taskId` уходит вместе с событием в очереди синхронизации |
| **Mobile (Flutter, Android)** | Общий адаптивный WebReact-интерфейс, те же сценарии и роли, сохранение XLSX/PDF через Android; предыдущий клиент с SQLite доступен для отправки старой очереди |

Локальное событие хранит `TaskId`, поэтому офлайн-запись уходит на сервер вместе
с задачей и после синхронизации получает в истории название задачи (`taskTitle`).
Подзадачи хранятся только на сервере: без связи добавление отклоняется с
понятным сообщением.

---

## Быстрый старт

### Способ 1: Docker (рекомендуемый)

Один контейнер = API + React PWA. База данных — отдельный контейнер PostgreSQL.

```bash
docker compose up --build
```

Сервер будет доступен на **http://localhost:8080** (Swagger: `/swagger`).

При первом запуске автоматически:
- Применяются миграции EF Core
- Создаются seed-пользователи (пароли — только для локальной разработки):
  - **Директор:** `director@worktime.local` / `Director@123`
  - **Админ:** `admin@worktime.local` / `Admin@123`
  - **Руководитель:** `manager@worktime.local` / `Manager@123`
  - **Сотрудник (ответственный):** `employee@worktime.local` / `Employee@123`
  - **Рабочий:** `worker@worktime.local` / `Worker@123`

  А также справочные проекты, их участники с проектными ролями, задачи,
  подзадачи и устройства для сотрудников.

Остановить всё:
```bash
docker compose down
```

### Способ 2: Локальная разработка (PowerShell / Bash)

**Требования:** Docker Desktop, .NET 8 SDK, Node 18+

#### Windows (PowerShell)
```powershell
.\start-dev.ps1
```

#### Linux / macOS (Bash)
```bash
chmod +x start-dev.sh
./start-dev.sh
```

Запускает параллельно:
- PostgreSQL через `docker compose up -d postgres`
- .NET сервер (горячая перезагрузка)
- Vite dev-сервер с проксированием `/api` на сервер

Сервисы доступны на:
| Сервис | URL |
|--------|-----|
| React PWA | http://localhost:5173 |
| .NET Server | http://localhost:5114 |
| Swagger | http://localhost:5114/swagger |
| PostgreSQL | localhost:15432 |

Остановка: `Ctrl+C` — скрипт аккуратно остановит все сервисы.

---

## Ручной запуск (покомпонентно)

### 1. PostgreSQL через Docker

```bash
docker compose up -d postgres
```

База данных:
- Хост: `localhost:15432`
- БД: `worktime`
- Пользователь: `worktime`
- Пароль: `worktime_dev_password`

### 2. Сервер

```bash
cd WorkTime.Server
dotnet run
```

Сервер запускается на `https://localhost:7132` / `http://localhost:5114`.

При первом запуске автоматически применяются миграции EF Core и создаются seed-пользователи.

### 3. Веб-клиент (React PWA)

Требуется Node.js 20+ с npm (`winget install OpenJS.NodeJS.LTS`).

```bash
cd WorkTime.WebReact
npm install
npm run dev      # режим разработки (http://localhost:5173)
npm run build    # сборка в dist/
```

Сервер автоматически раздаёт собранную PWA из `WorkTime.WebReact/dist/` (при наличии папки).

> Если `nodejs.org` и `registry.npmjs.org` недоступны в вашей сети, укажите рабочее зеркало:
> ```bash
> npm install --registry=https://mirrors.tencent.com/npm/
> ```
> Бинарник Node.js для такой сети можно взять на `https://cdn.npmmirror.com/binaries/node/`.

> **Важно.** После правок в `src/` папку `dist/` нужно пересобирать: сервер отдаёт именно её,
> поэтому без `npm run build` в браузере останется старый интерфейс.

### 4. Консольный клиент

```bash
cd WorkTime.Client
dotnet run
```

При запуске потребуется ввести email и пароль (используйте seed-учётные данные).

Локальная база — `worktime-local.db` в папке запуска (путь настраивается).

### 5. Десктопный клиент (Avalonia)

```bash
cd WorkTime.Desktop
dotnet run
```

Кроссплатформенный GUI-клиент (Windows / Linux, включая RED OS): крупные кнопки
«Начать день / Перерыв / Вернуться / Закончить», выбор проекта, индикатор очереди
синхронизации. Работает офлайн: события пишутся в локальный SQLite и уходят на
сервер при появлении связи. Адрес сервера задаётся в окне входа (по умолчанию
`http://localhost:8080`).

UI собран кодом на C# без XAML, поэтому проект одинаково собирается на Windows и
Linux и не зависит от генераторов имён Avalonia.

### 6. Мобильный клиент (Flutter, Android)

```bash
cd WorkTime.Mobile
flutter pub get
flutter run          # сборка и запуск на подключённом устройстве/эмуляторе
```

Android-приложение (минимум Android 8.0): крупные кнопки «Начать день /
Перерыв / Закончить день», выбор проекта, сводка за день, история записей с
возможностью правки и удаления, индикатор очереди синхронизации. Работает
офлайн: события пишутся в локальный SQLite (`sqflite`) и уходят на сервер при
появлении связи. Идентичность устройства и сессия хранятся в SharedPreferences.

Для локального сервера в эмуляторе Android адрес — `http://10.0.2.2:8080`
(подставляется по умолчанию); на физическом устройстве нужно указать LAN-IP
машины с сервером. Подробности сборки и прогона — в разделе
«Мобильный клиент (FR19) — реализация» ниже.

---

## Публикация для RED OS (Linux x64)

Десктоп-клиент собирается из Windows и копируется на RED OS — устанавливать
.NET SDK на целевой машине **не нужно** (self-contained публикация включает
все зависимости, включая `libSkiaSharp.so`, `libe_sqlite3.so`, `libcoreclr.so`).

### Шаг 1. Требования на Windows

- .NET 8 SDK (любой источник, даже 11.0 — кросс-публикация работает из SDK 11)
- Командная строка (PowerShell / bash)

### Шаг 2. Публикация

```powershell
cd WorkTime.Desktop
dotnet publish -c Release -r linux-x64 --self-contained true -o ..\Desktop-RED-OS
```

Через 1-2 минуты в папке `Desktop-RED-OS` появится полный набор файлов (~100 МБ).

### Шаг 3. Копирование на RED OS

Скопируйте папку `Desktop-RED-OS` на RED OS любым способом (флешка, SCP,
Git-репозиторий). Пример через SCP:

```bash
# С Windows (PowerShell):
scp -r Desktop-RED-OS user@red-os-ip:/home/user/WorkTime-Desktop

# С Windows (WinSCP / FileZilla):
# скопировать папку Desktop-RED-OS в /home/user/WorkTime-Desktop
```

### Шаг 4. Настройка прав на RED OS

```bash
ssh user@red-os-ip
chmod +x WorkTime-Desktop/WorkTime.Desktop
```

### Шаг 5. Системные зависимости RED OS

На RED OS (как и на любом Linux) при первом запуске могут потребоваться
базовые X11/Wayland-библиотеки:

```bash
# Если пакетный менеджер `apt`:
sudo apt update
sudo apt install -y libx11-6 libxcomposite1 libxcursor1 libxdamage1 \
    libxfixes3 libxi6 libxrandr2 libxrender1 libxss1 libxtst6 \
    libasound2 libnss3 libdbus-1-3 libdrm2 libwayland-client0 libxkbcommon0

# Если используется `yum`/`dnf`:
sudo dnf install -y libX11 libXcomposite libXcursor libXdamage libXfixes \
    libXi libXrandr libXScrnSaver libXtst alsa-lib nss dbus-libs \
    libdrm wayland libxkbcommon
```

> **Примечание:** на RED OS 1.8+ (с GUI-окружением) эти библиотеки обычно уже
> присутствуют — если при запуске появляется окно с ошибкой «Не удалось
> загрузить libSkiaSharp.so», проверьте наличие `libX11` и `libglvnd`.

### Шаг 6. Запуск

```bash
cd /home/user/WorkTime-Desktop
./WorkTime.Desktop
```

При первом запуске откроется окно входа. Введите адрес сервера (по умолчанию
`http://localhost:8080`) и учётные данные.

---

## Конфигурация сервера

| Ключ | Файл | Назначение |
|------|------|-----------|
| `ConnectionStrings:WorkTimeDatabase` | appsettings.*.json | Строка подключения PostgreSQL |
| `Jwt:Key`, `Jwt:Issuer`, `Jwt:Audience` | appsettings.json | Параметры JWT |
| `TimeEditing:EmployeeEditWindowDays` | appsettings.json | FR7: окно ручной правки прошлых периодов для Employee/Manager (по умолчанию 7 дней, Admin правит любые периоды) |

---

## API Endpoints

### Аутентификация
| Метод | Путь | Описание |
|-------|------|----------|
| POST | `/api/auth/register` | Регистрация |
| POST | `/api/auth/login` | Вход, получение JWT |

### Рабочие события
| Метод | Путь | Описание |
|-------|------|----------|
| POST | `/api/workevents` | Создать событие |
| GET | `/api/workevents` | Получить все события |
| GET | `/api/workevents/{id}` | Получить по ID |
| GET | `/api/workevents/user/{userId}` | События пользователя |
| GET | `/api/workevents/sync` | Синхронизация по дате |
| GET | `/api/workevents/events/since` | События с ServerOrder |
| POST | `/api/workevents/batch` | Пакетная синхронизация |

### Синхронизация
| Метод | Путь | Описание |
|-------|------|----------|
| POST | `/api/sync/operations` | Отправка операций в очередь |

### Устройства
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/devices` | Список устройств |
| POST | `/api/devices` | Регистрация устройства |
| DELETE | `/api/devices/{id}` | Удаление устройства |

### Пользователи
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/users` | Список пользователей (Manager+) |
| GET | `/api/users/{id}` | Пользователь по ID (Manager+) |
| POST | `/api/users` | Создание (Admin) |
| PUT | `/api/users/{id}` | Обновление (Admin) |
| DELETE | `/api/users/{id}` | Удаление (Admin) |
| POST | `/api/users/{id}/block` | Блокировка (Admin) |
| POST | `/api/users/{id}/unblock` | Разблокировка (Admin) |

### Проекты
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/projects` | Список **доступных** проектов с `myRole`/`taskCount` (Employee — только где он участник; Manager — свои и общие; Admin/Director — все) |
| POST | `/api/projects` | Создание (Manager+) |
| PUT | `/api/projects/{id}` | Обновление (Manager проекта / Admin / Director) |
| DELETE | `/api/projects/{id}` | Удаление (Admin / Director) |
| GET | `/api/projects/{id}/members` | Участники проекта с проектными ролями (Admin / Manager проекта) |
| POST | `/api/projects/{id}/members` | Добавить участника с ролью `Member`/`Responsible` (Admin / Manager проекта) |
| PUT | `/api/projects/{id}/members/{userId}` | Изменить проектную роль участника (Admin / Manager проекта) |
| DELETE | `/api/projects/{id}/members/{userId}` | Удалить участника (Admin / Manager проекта) |

Привязка пользователь↔проект **жёсткая**: пользователь видит только проекты, где он
состоит участником. Сервер проверяет привязку при создании записи: Employee не может
поставить запись в чужой проект (400).

### Задачи и подзадачи
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/tasks/my` | Задачи, доступные текущему пользователю (с `trackedMinutes`/`subtaskMinutes`) |
| GET | `/api/tasks/project/{projectId}` | Задачи проекта (участник проекта и выше) |
| GET | `/api/tasks/{id}` | Задача по ID |
| POST | `/api/tasks` | Создать задачу (Manager / Director / Responsible проекта), срок задаётся `durationDays` |
| PUT | `/api/tasks/{id}` | Обновить задачу/статус/исполнителя (Manager / Director / Responsible) |
| DELETE | `/api/tasks/{id}` | Удалить задачу (Manager / Director / Responsible) |
| GET | `/api/tasks/{id}/subtasks` | Подзадачи задачи |
| POST | `/api/tasks/{id}/subtasks` | Добавить подзадачу (исполнитель / участник с правом трекинга) |
| PUT | `/api/tasks/{id}/subtasks/{subtaskId}` | Обновить подзадачу (автор / Manager / Director) |
| DELETE | `/api/tasks/{id}/subtasks/{subtaskId}` | Удалить подзадачу (автор / Manager / Director) |

### Права на редактирование записей (FR7)
Проверка идёт через `PeriodEditGuard` на сервере, UI только скрывает недоступные кнопки:

| Роль | Edit / Delete |
|------|---------------|
| Employee | ❌ всегда (окно = 0 дней) |
| Manager | ✅ только записи за последние 7 дней |
| Admin | ✅ любой период |
| Director | ✅ любой период |

### Временные записи
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/timeentries` | Список (с фильтрами) |
| POST | `/api/timeentries` | Создание |
| PUT | `/api/timeentries/{id}` | Обновление |
| DELETE | `/api/timeentries/{id}` | Удаление |

### Отчёты
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/reports/summary` | Сводка по пользователю |
| GET | `/api/reports/team` | Сводка по команде (Manager+) |
| GET | `/api/reports/team/by-project` | Сводка по команде с группировкой по проектам (Manager+) |
| GET | `/api/reports/tasks` | Учёт времени **по задачам и исполнителям** (Manager / Admin / Director / ответственные в проектах; рабочим 403) |
| GET | `/api/reports/export/pdf` | Экспорт PDF — **только Admin/Director**, свои записи |
| GET | `/api/reports/export/xlsx` | Экспорт XLSX (Employee — своих; Manager+ — любых) |
| POST | `/api/reports/export/pdf` | Сводный PDF по фильтрам (только Admin): `{ from, to, userIds?, projectIds? }` |

### Рабочие события (расширенные фильтры)
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/workevents?userId={guid}` | Все события (Admin — любого пользователя, Employee — только свои). В ответе поле `userName` (ФИО) |

### Аудит (Admin)
| Метод | Путь | Описание |
|-------|------|----------|
| GET | `/api/auditlogs` | Журнал действий |

## Local-first архитектура

1. **Офлайн-приоритет:** все действия сохраняются в локальную БД (SQLite / IndexedDB)
2. **Очередь синхронизации (SyncQueue):** операции накапливаются и отправляются при восстановлении соединения
3. **Идемпотентность:** повторная отправка не создаёт дубликатов (через `Idempotency-Key` и проверку ID)
4. **Разрешение конфликтов:** upsert по первичному ключу (`Id`) с сохранением
   порядка применения по `ServerOrder`. Сравнение временных меток (Last Write Wins),
   описанное в требованиях, на сервере **не реализовано** — см. «Соответствие требованиям»
5. **ServerOrder:** монотонная последовательность на сервере для упорядочивания событий

## Соответствие требованиям (FR/NFR)

Сверка по документу «Проектный практикум, 2-й семестр», таблицы 2–3.

### Функциональные требования

| ID | Требование | Статус | Где реализовано |
|----|-----------|--------|-----------------|
| FR1 | Фиксация начала рабочего дня | ✅ | `POST /api/workevents`, `WorkEventType.DayStart`; кнопки Dashboard/Desktop |
| FR2 | Фиксация окончания рабочего дня | ✅ | `WorkEventType.DayEnd` |
| FR3 | Фиксация начала перерыва | ✅ | `WorkEventType.BreakStart` |
| FR4 | Фиксация окончания перерыва | ✅ | `WorkEventType.BreakEnd` |
| FR5 | Выбор проекта/задачи | ✅ | `ProjectId` + `TaskId` в `WorkEvent`; Dashboard: выбор доступного проекта → задачи, кнопки «Начать/Пауза/Продолжить/Завершить» |
| FR6 | История своих записей | ✅ | `GET /api/workevents`, `GET /api/timeentries`; таблица в Dashboard |
| FR7 | Ручная корректировка с ограничением по прошлым периодам | ✅ | `PeriodEditGuard`: окно `TimeEditing:EmployeeEditWindowDays` (7 дн.) для Employee/Manager, Admin без ограничений |
| FR8 | Автоподсчёт продолжительности и остатка дня | ✅ | `ReportSummary.RemainingMinutes` («до 8 часов»), таймер в Dashboard |
| FR9 | Локальная БД с полной офлайн-работой | ✅ | SQLite (Console/Desktop), IndexedDB (PWA), outbox-очередь |
| FR10 | **Фоновая** синхронизация при восстановлении связи | ✅ | Три клиента реагируют на возврат сети без действий пользователя: **PWA** — `src/offlineSync.js` (слушатель `online`, сообщение `SYNC_OUTBOX` от service worker с Background Sync-тегом `sync-outbox`, `visibilitychange`); **Desktop** — `NetworkChange.NetworkAvailabilityChanged` + таймер 20 с; **Mobile** — `connectivity_plus` + таймер 30 с (`ConnectivityWatcher`). Параллельные проходы дедуплицируются (`syncInFlight`, `_syncing`, `_inFlight`). Очередь `SyncQueue`/outbox и идемпотентность сохранены |
| FR11 | Авторизация и аутентификация (JWT) | ✅ | `AuthController`, BCrypt, claims в JWT |
| FR12 | Ролевая модель Employee/Manager/Admin/Director | ✅ | `Models/Roles.cs`, проверки ролей в контроллерах и политики в `Program.cs`, `RoleBadge` в UI |
| FR13 | Просмотр записей команды руководителем | ✅ | `ManagerView.jsx`, `GET /api/users` доступен Manager |
| FR14 | Сводные отчёты (сотрудники/проекты/периоды) | ✅ | `GET /api/reports/team/by-project` |
| FR15 | Экспорт в PDF и XLSX | ✅ | QuestPDF + ClosedXML, эндпоинты `reports/export/*` |
| FR16 | CRUD пользователей администратором | ✅ | `UsersController` + `AdminView` (создание, редактирование ФИО/роли/блокировки, удаление) |
| FR17 | Просмотр аудита действий | ✅ | `AuditLogsController`, вкладка «Аудит» в AdminView |
| FR18 | Веб-интерфейс (React) | ✅ | `WorkTime.WebReact` (React 18 + Vite, PWA) |
| FR19 | **Мобильные приложения (Android/iOS)** | ✅ Android / ⚠️ iOS | `WorkTime.Mobile` (Flutter 3.50, Dart 3.14): вход по JWT, локальная SQLite, офлайн-очередь, push/pull-синхронизация, отметки дня, корректировка и удаление записей. APK собирается (`flutter build apk`), `flutter analyze` без замечаний, 27 тестов. iOS на Windows собрать нельзя (нужен macOS + Xcode) — оставлено как направление развития |
| FR20 | Десктоп (Windows/Linux/RED OS) | ✅ | `WorkTime.Desktop` (Avalonia 11, UI на C# без XAML), мануал публикации для RED OS |

### Дополнительные требования преподавателя

| ID | Требование | Статус | Где реализовано |
|----|-----------|--------|-----------------|
| FR21 | Роль **Director** — суперпользователь со всеми правами | ✅ | `Roles.Director` (⊃ Admin ⊃ Manager), политики `RequireManager`/`RequireAdmin` включают Director, `Director` видит Dashboard + ManagerView + AdminView; `PeriodEditGuard` — без ограничений периода; тесты `TasksAndRolesTests` |
| FR22 | Руководитель создаёт проекты и назначает **ответственных** с проектной ролью | ✅ | `POST /api/projects` (Manager+), `ProjectMember.ProjectRole = Member/Responsible`, `ProjectsController` members-эндпоинты, вкладка «Проекты» в `ManagerView` |
| FR23 | Ответственные создают задачи проекта со сроком на N суток/месяцев и назначают исполнителей; сами тоже могут выполнять | ✅ | `POST /api/tasks` c `durationDays` (Manager / Director / Responsible), `AssigneeId`; `ProjectAccess.CanManageTasks` / `CanTrackTask` |
| FR24 | Пользователь выбирает доступный проект → задачу, ставит на паузу и продолжает | ✅ | `GET /api/tasks/my`, `Dashboard.jsx` (проект → задача → «Начать/Пауза/Продолжить/Завершить»), автосмена статуса `ProjectTaskStatus` |
| FR25 | Подзадачи с отметкой времени и текстовым описанием выполненного | ✅ | `TaskSubtask` (`Title`, `Description`, `MinutesSpent`, `IsCompleted`), `POST/PUT/DELETE /api/tasks/{id}/subtasks`, модалка подзадач в Dashboard |
| FR26 | Учёт времени **по задачам**, а не по личному времени пользователя | ✅ | `WorkEvent.TaskId` + авто-подстановка `ProjectId`, `GET /api/reports/tasks` (`ComputeTrackedByTaskAndUser`), отчёт «Задачи» в `ManagerView` |

### Нефункциональные требования

| ID | Требование | Статус | Комментарий |
|----|-----------|--------|-------------|
| NFR1 | Доступность 99,9 % | ➖ не измерялось | Нет мониторинга/алертинга; для учебного проекта не заявлено |
| NFR2 | До 50 одновременных пользователей | ➖ не измерялось | Нет нагрузочного тестирования; горизонтальное масштабирование не проверялось |
| NFR3 | Отклик API p95 ≤ 200 мс | ➕ выполнено на наблюдаемых данных | Ответы локального Docker-сервера — единицы–десятки мс; **формального замера p95 не было** |
| NFR4 | Синхронизация очереди до 50 записей ≤ 5 с | ➖ не измерялось | `BulkUpsertService` (COPY + upsert) спроектирован для пакетной загрузки, но время не замерено |
| NFR5 | Android 8+ | ✅ | `WorkTime.Mobile`: `minSdk = 26` (Android 8.0), сборка APK подтверждена |
| NFR6 | Windows 10+, RED OS 7+ | ✅ | Собран и запущен на Windows; `linux-x64` self-contained опубликован (ELF проверен), на реальной RED OS не тестировалось |
| NFR7 | Офлайн неограниченно по времени | ✅ | Локальная БД + очередь без таймаута хранения |

### Расхождения с документом

1. **Разрешение конфликтов.** В разделе «Подход к решению проблемы» описан *Last Write Wins*
   со сравнением временных меток. Сервер реализует **upsert по первичному ключу `Id`**
   (`ON CONFLICT ("Id") DO UPDATE`) с сохранением порядка по `ServerOrder`: более поздняя
   по `ServerOrder` операция перезаписывает запись целиком, независимо от того, какая
   временная метка в данных больше. Повторная отправка той же операции не создаёт
   дубликатов, но «более свежая» правка с другого устройства победит только за счёт
   порядка приёма, а не сравнения меток.
2. **Поля `sync_version` / `last_modified` / `sync_status`** из проекта структуры БД
   частично не соответствуют реализации: `User.SyncVersion` присутствует в модели,
   но нигде не используется; `TimeEntry` не имеет `LastModified`/`SyncStatus`
   (используется `UpdatedAt`); enum `SyncStatus` в коде не применяется.
   Фактически роль версии выполняет `WorkEvent.DeviceSeq` + `ServerOrder`.
3. **Локальная БД мобильного клиента** по документу — Hive; реализована **SQLite**
   (`sqflite`) с копией серверной схемы `WorkEvents`. Выбор обоснован тем, что схема
   совпадает с `WorkTime.Client.Data.LocalDbContext` один в один, поэтому одна и та же
   запись проходит bulk-upsert без дополнительных преобразований; Hive — документная БД
   и потребовала бы отдельного отображения сущностей.
4. **Redis (опционально)** не используется: очереди и идемпотентность реализованы
   через PostgreSQL. Требование помечено как опциональное, отступление допустимо.

### Мобильный клиент (FR19) — реализация

`WorkTime.Mobile` — приложение на Flutter (Dart), реализованное по тому же
local-first контракту, что десктопный и консольный клиенты.

| Слой | Файл | Что делает |
|------|------|-----------|
| Модель | `lib/models/work_event.dart` | `WorkEvent`, `WorkEventType`, `SyncStatus`. enum → строка в REST (`JsonStringEnumConverter`) и число в SQLite |
| Хранилище | `lib/storage/local_event_store.dart` | SQLite `worktime-local.db` (v2, схема = `LocalDbContext`), очередь Pending, `DeviceSeq`, сводка `summarize` |
| API | `lib/services/api_client.dart` | login, регистрация устройства, POST/PUT/DELETE событий, sync-выгрузка; разбор userId из JWT |
| Идентичность | `lib/services/device_identity.dart` | стабильный device id и сессия в SharedPreferences |
| Синхронизация | `lib/services/sync_service.dart` | push очереди → pull чужих устройств → самолечение при «Device does not exist» |
| UI | `lib/screens/login_screen.dart`, `home_screen.dart` | вход (FR11); крупные кнопки «Начать день / Перерыв / Закончить день», статус, сводка, история с правкой и удалением, индикатор синхронизации |

Ключевые решения, согласованные с сервером:
- `PUT /api/WorkEvents/{id}` отправляет **все три поля** (`type`, `timestamp`,
  `projectId`) — сервер присваивает `Type` безусловно, отсутствие поля сбросило бы его в `StartWork`;
- правка/удаление записи старше 7 дней не блокируется на клиенте — `PeriodEditGuard`
  на сервере вернёт 400 с текстом, который показывается пользователю (FR7);
- адреса по умолчанию: эмулятор Android видит хост как `http://10.0.2.2:8080`,
  на телефоне нужно указать LAN-IP машины с сервером (поле настраивается на экране входа).

**Сборка и запуск (Windows):**

```powershell
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
flutter pub get
flutter analyze          # замечаний нет
flutter test             # 27 тестов (контракт + widget + connectivity)
flutter build apk --debug
flutter build apk --release   # 50.1 MB, build\app\outputs\flutter-apk\app-release.apk
# APK: build\app\outputs\flutter-apk\app-debug.apk
```

> Если `repo.maven.apache.org` недоступен в сети, Gradle падает на загрузке Kotlin-плагина
> (`Connection reset`). Тогда временно замените `mavenCentral()` на зеркало
> `https://maven.aliyun.com/repository/public` в `android/settings.gradle.kts`
> (блок `pluginManagement.repositories`) и `android/build.gradle.kts` (`allprojects.repositories`),
> соберите APK и верните `mavenCentral()` обратно.

Запуск на эмуляторе:

```powershell
flutter emulators --launch Medium_Phone_API_37.0
flutter run              # либо flutter install после сборки
```

Сервер для проверки поднимается как обычно (`docker compose up -d`, `:8080`);
учётка сотрудника — `employee@worktime.local` / `Employee@123`.

**Живой прогон на эмуляторе Android 37.0 (24.11.2026):**

1. Запущен AVD `Medium_Phone_API_37.0`, установлен APK через `adb install`.
2. Экран входа: адрес `10.0.2.2:8080`, email/пароль сотрудника → вход по JWT.
3. Главный экран: pull-синхронизация подтянула историю с сервера (зелёные облачка ✓),
   список проектов загружен, сводка рассчитана.
4. Тап «Начать день» → `StartWork` записан в локальную БД, мгновенно отправлен,
   статус изменился на «Работаю», кнопка сменилась на «Перерыв — начало».
5. Сообщение `Начало дня: записано. отправлено: 1`.

**Ограничение по iOS:** собрать IPA на Windows нельзя — требуется macOS с Xcode.
FR19 закрывается Android-клиентом; iOS остаётся направлением развития (код
не содержит Android-специфичных вызовов, кроме `dart:io Platform`, поэтому
портирование сводится к сборке под iOS).

## Структура проекта

```
WorkTimeSystem/
├── WorkTime.Server/              # Сервер API
│   ├── Controllers/              # Auth, WorkEvents, Sync, Users, Projects, Tasks, Reports, etc.
│   ├── Models/                   # User, WorkEvent, Project, ProjectTask, TaskSubtask, Roles, etc.
│   ├── DTOs/                     # Request/Response объекты
│   ├── Services/                 # SyncQueueProcessor, BulkUpsert, Idempotency, ProjectAccess, DbSeeder
│   ├── Middleware/               # IdempotencyMiddleware
│   ├── Data/                     # WorkTimeDbContext
│   ├── Migrations/               # EF Core миграции
│   └── Dockerfile                # Контейнер образа сервера
├── WorkTime.Client/              # Консольный клиент (C#, SQLite) — общий local-first слой
│   ├── Models/                   # LocalWorkEvent (включая TaskId)
│   ├── Services/                 # SyncService, TaskApi (задачи и подзадачи)
│   └── Storage/                  # LocalEventStore (миграция колонки TaskId)
├── WorkTime.Desktop/             # Десктопный клиент (Avalonia, UI на C# без XAML)
│   ├── MainWindow.cs             # Проект → задача, старт/пауза/продолжить/завершить
│   ├── SubtasksWindow.cs         # Подзадачи с временем и описанием
│   └── Services/                 # DesktopApiClient, DesktopPaths
├── WorkTime.Mobile/              # Мобильный клиент (Flutter, Android)
│   ├── lib/models/               # WorkEvent, WorkEventType, SyncStatus (+ taskId)
│   ├── lib/storage/              # LocalEventStore (SQLite, версия 3 — колонка TaskId)
│   ├── lib/services/             # ApiClient (+ задачи/подзадачи), DeviceIdentity, SyncService, ConnectivityWatcher
│   ├── lib/screens/              # LoginScreen, HomeScreen (+ панель подзадач)
│   └── android/                  # Gradle-проект, AndroidManifest
├── WorkTime.ClientSdk/           # PWA SDK (IndexedDB, синхронизация)
├── WorkTime.WebReact/            # React PWA
│   ├── public/
│   │   └── service-worker.js     # Background Sync (sync-outbox)
│   ├── src/
│   │   ├── components/           # Login, Dashboard, ManagerView, AdminView
│   │   ├── api.js                # API-клиент с JWT
│   │   ├── pwaClient.js          # Мост к SDK
│   │   ├── offlineSync.js        # Фоновая синхронизация (FR10)
│   │   └── registerServiceWorker.js
├── WorkTime.Server.Tests/        # Модульные тесты сервера
├── WorkTime.Server.IntegrationTests/  # Интеграционные тесты (WebApplicationFactory)
├── docker-compose.yml            # Docker: PostgreSQL + сервер
├── start-dev.ps1                 # Windows: локальный запуск всех сервисов
├── start-dev.sh                  # Linux/macOS: локальный запуск всех сервисов
└── .dockerignore                 # Игнор для docker build
```

## Тестирование

```bash
# Тесты сервера: 41 модульный + 5 интеграционных = 46 тестов
dotnet test WorkTimeSystem.slnx

# Только модульные (без Docker)
dotnet test WorkTime.Server.Tests/WorkTime.Server.Tests.csproj

# Сервер
dotnet build WorkTime.Server/WorkTime.Server.csproj

# Клиенты
dotnet build WorkTime.Client/WorkTime.Client.csproj
dotnet build WorkTime.Desktop/WorkTime.Desktop.csproj

# Веб-клиент
cd WorkTime.WebReact && npm install && npm run build

# Мобильный клиент (нужны Flutter SDK и JAVA_HOME из Android Studio)
cd WorkTime.Mobile && flutter analyze && flutter test
```

Итого: **46** тестов на .NET-стороне (41 модульный + 5 интеграционных) и
**27** тестов мобильного клиента (контракт JSON/SQLite + widget + connectivity) — **73**.

CI (`.github/workflows/ci.yml`) собирает всё решение на ubuntu-latest в Release и
прогоняет тесты против PostgreSQL-сервиса. Мобильный клиент в CI **не** собирается:
Android SDK и эмулятор в раннере не настроены, проверка выполняется локально
командами выше.

### Сквозная проверка (E2E)

Требует запущенного Docker Desktop. Образ собирается автоматически при `up`:

```powershell
docker compose up -d
.\verify-e2e.ps1
```

> **Важно: образ нужно пересобирать после изменений.**
> Docker-образ `worktimesystem-server` содержит и API, и **собранную** PWA
> (`wwwroot`), причём сборка веба выполняется внутри образа (`npm ci && npm run build`).
> Поэтому в `docker-compose.yml` у сервиса `server` стоит `pull_policy: build`:
> `docker compose up -d` пересобирает образ сам, и старый интерфейс не поднимется.
> Пересборка занимает около минуты; чтобы пропустить её, используйте
> `docker compose up -d --no-build`.
>
> Если пересборка всё же не произошла (например, старый Docker Compose игнорирует
> `pull_policy`), соберите явно:
> ```powershell
> docker compose build server
> docker compose up -d --force-recreate --no-build server
> ```
> Признак проблемы: `docker compose images server` показывает образ, созданный
> раньше последнего `git pull`.
>
> Если страница всё ещё отдаёт старый бандл — сбросьте кэш service worker в DevTools
> (Application → Service Workers → Unregister) и обновите страницу с `Ctrl+F5`:
> SW кэширует `index.html` под именем `worktime-static-v5`. Cookie и localStorage при
> этом сохраняются, а после активации новой версии SW вкладка перезагружается сама
> (`controllerchange` в `src/registerServiceWorker.js`).
>
> Если в `localStorage` остался токен, выданный прошлым сервером, сервер ответит `401`
> и PWA сама вернёт пользователя на форму входа (`onUnauthorized` в `src/api.js`),
> а не оставит пустые списки.
>
> Проверка «на другой машине», что подтянут и поднят именно свежий код:
> ```powershell
> git log --oneline -1                              # ожидаем последний коммит ветки
> docker compose images server                      # у образа дата не раньше git pull
> curl.exe -s http://localhost:8080/ | Select-String 'assets/index-'
> ```
> Имя бандла в ответе сервера должно совпадать с `WorkTime.WebReact/dist/index.html`
> из репозитория (например `index-aKgIqn7e.js`).

Скрипт проверяет на живом сервере: FR7 (блокировка правки старых периодов),
FR13 (Manager читает список пользователей), FR14 (отчёт по команде с группировкой
по проектам), FR15 (экспорт PDF/XLSX), FR16 (установка и снятие блокировки через
`PUT /api/users/{id}`, запрет блокировки собственной учётной записи, запрет удаления
проекта с привязанными записями). Успешные проверки печатаются как `OK ...`,
ошибки — как `FAIL ...`.

### Мобильный клиент: где лежит готовый APK

Собранные пакеты лежат **локально** в каталоге сборки Flutter (в git не попадают,
`WorkTime.Mobile/build/` в `.gitignore`):

```
C:\Users\Mrwar\source\repos\WorkTimeSystem\WorkTime.Mobile\build\app\outputs\flutter-apk\
├── app-release.apk   (51 МБ — ставить на телефон)
└── app-debug.apk     (166 МБ — для отладки)
```

Установка на телефон: скопируйте `app-release.apk` на устройство (USB, Telegram
«Избранное», облако) и откройте файл; потребуется разрешить установку из
неизвестных источников. Пакет подписан debug-ключом, поэтому обновление поверх
версии из Play Market невозможно.

**Адрес сервера.** По умолчанию приложение обращается к `http://10.0.2.2:8080` —
это хост-машина для эмулятора Android. На реальном телефоне в поле «Сервер» на
экране входа укажите IP компьютера в локальной сети и порт `8080`:

```
http://192.168.1.50:8080
```

IP смотрите командой `ipconfig` (`IPv4-адрес` активного адаптера) — у каждого
компьютера он свой. Телефон и компьютер должны быть в одной сети Wi-Fi, а сервер —
запущен (`docker compose up -d`). Адрес сохраняется в приложении, повторно вводить
не нужно.

Пересобрать APK после правок мобильного клиента:

```powershell
cd WorkTime.Mobile
flutter build apk --release
```
