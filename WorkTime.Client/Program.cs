using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using WorkTime.Client.Data;
using WorkTime.Client.Models;
using WorkTime.Client.Services;
using WorkTime.Client.Storage;

// ============================================================
// WorkTime Console Client
// Local-first: все события сохраняются в SQLite, синхронизация
// выполняется при наличии соединения с сервером.
// Учёт времени ведётся по задачам проектов: пользователь выбирает
// доступный проект → задачу и ставит её на паузу/продолжает.
// ============================================================

var httpClient = new HttpClient
{
    BaseAddress = new Uri("http://localhost:5114/")
};

// --- Авторизация ---
var (userId, deviceId, token) = await AuthenticateAsync(httpClient);

if (userId == Guid.Empty)
{
    Console.WriteLine("Не удалось авторизоваться. Завершение.");
    return;
}

await using var db = new LocalDbContext();

var store = new LocalEventStore(db);

await store.InitializeAsync();

var syncService = new SyncService(store, httpClient, token);
var taskApi = new TaskApi(httpClient);

// Выбранная задача: время пишется на неё, проект подставляется сервером.
TaskInfo? selectedTask = null;

Console.WriteLine();
Console.WriteLine($"Пользователь: {userId}");
Console.WriteLine($"Устройство:   {deviceId}");
Console.WriteLine();

while (true)
{
    Console.Clear();

    Console.WriteLine("1 — Выбрать проект и задачу");
    Console.WriteLine("2 — Начать/продолжить работу над задачей");
    Console.WriteLine("3 — Поставить задачу на паузу");
    Console.WriteLine("4 — Завершить задачу");
    Console.WriteLine("5 — Добавить подзадачу (что сделано и время)");
    Console.WriteLine("6 — Мои задачи");
    Console.WriteLine("7 — Показать локальные события");
    Console.WriteLine("8 — Синхронизировать события");
    Console.WriteLine("0 — Выход");
    Console.WriteLine();
    Console.WriteLine(selectedTask is null
        ? "Задача: не выбрана"
        : $"Задача: {selectedTask.Title} · {selectedTask.ProjectName}");
    Console.WriteLine();

    Console.Write("Выберите действие: ");

    var choice = Console.ReadLine();

    switch (choice)
    {
        case "1":
            selectedTask = await ChooseTaskAsync(taskApi, selectedTask);
            break;

        case "2":
            await CreateEventAsync(
                store,
                syncService,
                taskApi,
                userId,
                deviceId,
                WorkEventType.StartWork,
                selectedTask);
            break;

        case "3":
            await CreateEventAsync(
                store,
                syncService,
                taskApi,
                userId,
                deviceId,
                WorkEventType.StartBreak,
                selectedTask);
            break;

        case "4":
            await CreateEventAsync(
                store,
                syncService,
                taskApi,
                userId,
                deviceId,
                WorkEventType.EndWork,
                selectedTask);
            break;

        case "5":
            await AddSubtaskAsync(taskApi, selectedTask);
            break;

        case "6":
            await ShowMyTasksAsync(taskApi);
            break;

        case "7":
            await ShowEventsAsync(store);

            break;

        case "8":
            await syncService.SyncPendingEventsAsync();
            Pause();
            break;

        case "0":
            return;

        default:
            Console.WriteLine();
            Console.WriteLine("Неизвестная команда.");
            Pause();

            break;
    }
}

// ============================================================
// Авторизация: логин или регистрация
// ============================================================
static async Task<(Guid UserId, Guid DeviceId, string Token)> AuthenticateAsync(HttpClient httpClient)
{
    Console.WriteLine("=== WorkTime Console Client ===");
    Console.WriteLine();

    Console.Write("Email: ");
    var email = Console.ReadLine()?.Trim() ?? string.Empty;

    Console.Write("Пароль: ");
    var password = ReadPassword();

    Console.WriteLine();
    Console.WriteLine("Вход в систему...");

    try
    {
        var loginResponse = await httpClient.PostAsJsonAsync(
            "api/auth/login",
            new { email, password });

        if (!loginResponse.IsSuccessStatusCode)
        {
            Console.WriteLine($"Ошибка входа: HTTP {(int)loginResponse.StatusCode}");
            return (Guid.Empty, Guid.Empty, string.Empty);
        }

        var auth = await loginResponse.Content.ReadFromJsonAsync<AuthResponse>();

        if (auth is null || string.IsNullOrWhiteSpace(auth.Token))
        {
            Console.WriteLine("Пустой ответ сервера.");
            return (Guid.Empty, Guid.Empty, string.Empty);
        }

        // Декодируем JWT, чтобы получить userId
        var userId = DecodeUserId(auth.Token);

        if (userId == Guid.Empty)
        {
            Console.WriteLine("Не удалось извлечь userId из токена.");
            return (Guid.Empty, Guid.Empty, string.Empty);
        }

        // Регистрируем устройство (или используем сохранённое)
        var deviceId = await RegisterDeviceAsync(httpClient, auth.Token, userId);

        return (userId, deviceId, auth.Token);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Ошибка сети: {ex.Message}");
        return (Guid.Empty, Guid.Empty, string.Empty);
    }
}

static async Task<Guid> RegisterDeviceAsync(HttpClient httpClient, string token, Guid userId)
{
    // Пытаемся найти устройство на сервере
    httpClient.DefaultRequestHeaders.Authorization =
        new AuthenticationHeaderValue("Bearer", token);

    try
    {
        var devices = await httpClient.GetFromJsonAsync<List<DeviceDto>>("api/devices");

        if (devices is not null && devices.Any(d => d.UserId == userId))
        {
            return devices.First(d => d.UserId == userId).Id;
        }
    }
    catch
    {
        // Устройств нет или endpoint не существует — создаём новое
    }

    // Создаём новое устройство
    var platform = OperatingSystem.IsWindows() ? "Windows" : "Linux";
    var name = $"Console Client ({Environment.MachineName})";

    try
    {
        var response = await httpClient.PostAsJsonAsync(
            "api/devices",
            new { userId, name, platform });

        if (response.IsSuccessStatusCode)
        {
            var device = await response.Content.ReadFromJsonAsync<DeviceDto>();
            if (device is not null)
            {
                return device.Id;
            }
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Не удалось зарегистрировать устройство: {ex.Message}");
    }

    // Fallback: генерируем локальный ID устройства
    return Guid.NewGuid();
}

static Guid DecodeUserId(string token)
{
    try
    {
        var parts = token.Split('.');
        if (parts.Length < 2) return Guid.Empty;

        var payload = parts[1];
        var json = Base64UrlDecode(payload);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // JwtSecurityTokenHandler на сервере пишет полные URI-имена claim'ов,
        // JsonWebTokenHandler — короткие "nameid"/"sub": перебираем оба варианта.
        foreach (var name in new[]
        {
            "nameid",
            "sub",
            "NameIdentifier",
            "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier"
        })
        {
            if (root.TryGetProperty(name, out var el) &&
                Guid.TryParse(el.GetString(), out var id))
            {
                return id;
            }
        }
    }
    catch
    {
        // ignore
    }

    return Guid.Empty;
}

static string Base64UrlDecode(string input)
{
    var padded = input.Replace('-', '+').Replace('_', '/');
    switch (padded.Length % 4)
    {
        case 2: padded += "=="; break;
        case 3: padded += "="; break;
    }

    var bytes = Convert.FromBase64String(padded);
    return System.Text.Encoding.UTF8.GetString(bytes);
}

static string ReadPassword()
{
    var password = string.Empty;
    ConsoleKey key;

    do
    {
        var keyInfo = Console.ReadKey(intercept: true);
        key = keyInfo.Key;

        if (key == ConsoleKey.Backspace && password.Length > 0)
        {
            password = password[..^1];
            Console.Write("\b \b");
        }
        else if (key != ConsoleKey.Enter && key != ConsoleKey.Backspace)
        {
            password += keyInfo.KeyChar;
            Console.Write("*");
        }
    } while (key != ConsoleKey.Enter);

    return password;
}

// ============================================================
// Задачи
// ============================================================

static async Task<TaskInfo?> ChooseTaskAsync(TaskApi taskApi, TaskInfo? current)
{
    var projects = await taskApi.GetProjectsAsync();

    if (projects is null)
    {
        Console.WriteLine();
        Console.WriteLine("Сервер недоступен — выбрать задачу нельзя. Работайте офлайн.");
        Pause();
        return current;
    }

    if (projects.Count == 0)
    {
        Console.WriteLine();
        Console.WriteLine("Доступных проектов нет.");
        Pause();
        return current;
    }

    Console.WriteLine();
    Console.WriteLine("Доступные проекты:");
    Console.WriteLine();

    for (var i = 0; i < projects.Count; i++)
    {
        var role = projects[i].MyRole == "Manager" ? " — ответственный" : string.Empty;
        Console.WriteLine($"  {i + 1}. {projects[i].Name}{role}");
    }

    Console.WriteLine();
    Console.Write("Номер проекта (Enter — отмена): ");

    if (!int.TryParse(Console.ReadLine(), out var projectIndex) ||
        projectIndex < 1 || projectIndex > projects.Count)
    {
        return current;
    }

    var project = projects[projectIndex - 1];
    var tasks = await taskApi.GetMyTasksAsync(project.Id);

    if (tasks is null)
    {
        Console.WriteLine("Не удалось загрузить задачи проекта.");
        Pause();
        return current;
    }

    if (tasks.Count == 0)
    {
        Console.WriteLine();
        Console.WriteLine("В этом проекте нет задач, доступных вам.");
        Pause();
        return current;
    }

    Console.WriteLine();
    Console.WriteLine($"Задачи проекта «{project.Name}»:");
    Console.WriteLine();

    for (var i = 0; i < tasks.Count; i++)
    {
        var t = tasks[i];
        var access = t.CanTrack ? string.Empty : " [только просмотр]";
        var assignee = t.AssigneeName is null ? "общий пул" : t.AssigneeName;
        Console.WriteLine($"  {i + 1}. {t.Title}{access}");
        Console.WriteLine($"     срок до {t.DueDate.ToLocalTime():dd.MM.yyyy} · " +
                          $"{assignee} · таймер {Minutes(t.TrackedMinutes)} · " +
                          $"подзадачи {Minutes(t.SubtaskMinutes)}");
    }

    Console.WriteLine();
    Console.Write("Номер задачи (Enter — отмена): ");

    if (!int.TryParse(Console.ReadLine(), out var taskIndex) ||
        taskIndex < 1 || taskIndex > tasks.Count)
    {
        return current;
    }

    var selected = tasks[taskIndex - 1];

    if (!selected.CanTrack)
    {
        Console.WriteLine();
        Console.WriteLine("Эту задачу нельзя учитывать: она назначена другому сотруднику.");
        Pause();
        return current;
    }

    Console.WriteLine();
    Console.WriteLine($"Выбрана задача: {selected.Title}");

    return selected;
}

static async Task ShowMyTasksAsync(TaskApi taskApi)
{
    var tasks = await taskApi.GetMyTasksAsync();

    Console.WriteLine();

    if (tasks is null)
    {
        Console.WriteLine("Сервер недоступен — список задач не получен.");
        Pause();
        return;
    }

    if (tasks.Count == 0)
    {
        Console.WriteLine("Доступных задач нет.");
        Pause();
        return;
    }

    Console.WriteLine("Мои задачи:");
    Console.WriteLine();

    foreach (var t in tasks)
    {
        var access = t.CanTrack ? "можно учитывать" : "только просмотр";
        Console.WriteLine($"[{StatusLabel(t.Status)}] {t.Title} · {t.ProjectName}");
        Console.WriteLine($"     срок до {t.DueDate.ToLocalTime():dd.MM.yyyy} · " +
                          $"таймер {Minutes(t.TrackedMinutes)} · " +
                          $"подзадачи {Minutes(t.SubtaskMinutes)} ({t.SubtaskCount}) · {access}");
    }

    Pause();
}

static async Task AddSubtaskAsync(TaskApi taskApi, TaskInfo? task)
{
    Console.WriteLine();

    if (task is null)
    {
        Console.WriteLine("Сначала выберите задачу (пункт 1).");
        Pause();
        return;
    }

    Console.Write("Что сделано: ");
    var title = Console.ReadLine()?.Trim() ?? string.Empty;

    if (title.Length == 0)
    {
        Console.WriteLine("Заголовок обязателен.");
        Pause();
        return;
    }

    Console.Write("Описание результата (можно пусто): ");
    var description = Console.ReadLine()?.Trim();

    Console.Write("Затрачено минут (например 45): ");
    if (!int.TryParse(Console.ReadLine(), out var minutes) || minutes < 0)
    {
        Console.WriteLine("Нужно целое число минут.");
        Pause();
        return;
    }

    var ok = await taskApi.CreateSubtaskAsync(
        task.Id,
        title,
        string.IsNullOrWhiteSpace(description) ? null : description,
        minutes);

    Console.WriteLine();
    Console.WriteLine(ok
        ? "Подзадача сохранена."
        : "Не удалось сохранить подзадачу: нет связи или не хватает прав.");

    Pause();
}

// ============================================================
// События
// ============================================================

static async Task CreateEventAsync(
    LocalEventStore store,
    SyncService syncService,
    TaskApi taskApi,
    Guid userId,
    Guid deviceId,
    WorkEventType type,
    TaskInfo? task)
{
    if (task is null)
    {
        Console.WriteLine();
        Console.WriteLine("Сначала выберите задачу (пункт 1): время учитывается по задаче.");
        Pause();
        return;
    }

    var now = DateTime.UtcNow;

    var seq = await store.NextDeviceSeqAsync();

    var workEvent = new LocalWorkEvent
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        DeviceId = deviceId,
        Type = type,
        Timestamp = now,
        CreatedAt = now,
        SyncStatus = SyncStatus.Pending,
        DeviceSeq = seq,
        ProjectId = task.ProjectId,
        TaskId = task.Id
    };

    await store.AddAsync(workEvent);

    // Статус задачи на сервере — чтобы панель руководителя видела «в работе»
    // и «на паузе» сразу. Офлайн-ошибка не критична: событие уйдёт позже.
    await taskApi.UpdateTaskStatusAsync(task.Id, StatusForEvent(type));

    Console.WriteLine();
    Console.WriteLine("Событие сохранено локально.");
    Console.WriteLine();
    Console.WriteLine($"Тип:       {workEvent.Type}");
    Console.WriteLine($"Задача:    {task.Title}");
    Console.WriteLine($"Проект:    {task.ProjectName}");
    Console.WriteLine($"Время:     {workEvent.Timestamp:u}");
    Console.WriteLine($"Статус:    {workEvent.SyncStatus}");
    Console.WriteLine($"ID:        {workEvent.Id}");
    Console.WriteLine($"DeviceSeq: {workEvent.DeviceSeq}");

    // Отправляем сразу: если связи нет, запись останется в Pending.
    await syncService.SyncPendingEventsAsync();

    Pause();
}

static async Task ShowEventsAsync(LocalEventStore store)
{
    var events = await store.GetAllAsync();

    Console.WriteLine();
    Console.WriteLine("Локальные события:");
    Console.WriteLine();

    if (events.Count == 0)
    {
        Console.WriteLine("Событий пока нет.");
        Pause();
        return;
    }

    foreach (var workEvent in events)
    {
        Console.WriteLine(
            $"{workEvent.Timestamp:u} | " +
            $"{workEvent.Type,-10} | " +
            $"{workEvent.SyncStatus,-8} | " +
            $"{(workEvent.TaskId is null ? "без задачи" : workEvent.TaskId.ToString()),-36} | " +
            $"{workEvent.Id}");
    }

    Console.WriteLine();
    Console.WriteLine($"Всего событий: {events.Count}");

    Pause();
}

// ============================================================
// Вспомогательное
// ============================================================

static string Minutes(long minutes) =>
    minutes >= 60 ? $"{minutes / 60} ч {minutes % 60} мин" : $"{minutes} мин";

static string StatusLabel(string status) => status switch
{
    "InProgress" => "в работе",
    "Paused" => "на паузе",
    "Done" => "завершена",
    "Cancelled" => "отменена",
    _ => "новая"
};

static string StatusForEvent(WorkEventType type) => type switch
{
    WorkEventType.StartWork => "InProgress",
    WorkEventType.EndBreak => "InProgress",
    WorkEventType.StartBreak => "Paused",
    WorkEventType.EndWork => "Done",
    _ => "InProgress"
};

static void Pause()
{
    Console.WriteLine();
    Console.WriteLine("Нажмите Enter для продолжения...");
    Console.ReadLine();
}

// ============================================================
// DTOs
// ============================================================
record AuthResponse(string Token, string Role);

record DeviceDto(Guid Id, Guid UserId, string Name, string Platform);