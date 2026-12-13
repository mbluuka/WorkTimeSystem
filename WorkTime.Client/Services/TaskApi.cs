using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorkTime.Client.Services;

/// <summary>Проект из `GET /api/projects` (FR5).</summary>
public record ProjectInfo(
    Guid Id,
    string Name,
    string? Description,
    string MyRole = "Member",
    int TaskCount = 0);

/// <summary>Задача проекта из `GET /api/tasks/my`.</summary>
public record TaskInfo(
    Guid Id,
    Guid ProjectId,
    string? ProjectName,
    string Title,
    string? Description,
    Guid? AssigneeId,
    string? AssigneeName,
    string Status,
    DateTime StartDate,
    DateTime DueDate,
    long TrackedMinutes,
    long SubtaskMinutes,
    int SubtaskCount,
    bool CanTrack,
    bool CanManage);

/// <summary>Подзадача — запись о проделанной работе с отметкой времени.</summary>
public record SubtaskInfo(
    Guid Id,
    Guid TaskId,
    string Title,
    string? Description,
    int MinutesSpent,
    bool IsCompleted,
    DateTime? StartedAt,
    DateTime? EndedAt,
    DateTime CreatedAt);

/// <summary>
/// Доступ к задачам проектов и подзадачам.
///
/// Общий слой для консольного и десктопного клиентов: учёт времени ведётся
/// по задачам, поэтому и список задач, и отметки о проделанной работе
/// запрашиваются одинаково.
///
/// Ошибки сети не бросаются: методы возвращают `null` (или пустой список там,
/// где `null` не имеет смысла), чтобы клиент мог продолжить работать офлайн
/// и не стирать уже полученные данные.
/// </summary>
public class TaskApi
{
    private readonly HttpClient _http;

    public TaskApi(HttpClient httpClient)
    {
        _http = httpClient;
    }

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        };

    public async Task<List<ProjectInfo>?> GetProjectsAsync()
    {
        try
        {
            return await _http.GetFromJsonAsync<List<ProjectInfo>>("api/projects", JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Задачи, доступные пользователю: назначенные ему, общий пул его проектов
    /// и все задачи проектов, где он ответственный или руководитель.
    /// </summary>
    public async Task<List<TaskInfo>?> GetMyTasksAsync(Guid? projectId = null)
    {
        var url = "api/tasks/my";
        if (projectId.HasValue)
        {
            url += $"?projectId={projectId}";
        }

        try
        {
            return await _http.GetFromJsonAsync<List<TaskInfo>>(url, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<SubtaskInfo>?> GetSubtasksAsync(Guid taskId)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<SubtaskInfo>>(
                $"api/tasks/{taskId}/subtasks", JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Добавляет подзадачу: что сделано, сколько минут потрачено и описание
    /// результата. Возвращает false, если сервер недоступен или отклонил запрос.
    /// </summary>
    public async Task<bool> CreateSubtaskAsync(
        Guid taskId,
        string title,
        string? description,
        int minutesSpent)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"api/tasks/{taskId}/subtasks", new
            {
                title,
                description,
                minutesSpent,
                isCompleted = true
            }, JsonOptions);

            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Меняет статус задачи (`New/InProgress/Paused/Done/Cancelled`), чтобы
    /// состояние в панели руководителя совпадало с таймером сотрудника.
    /// </summary>
    public async Task<bool> UpdateTaskStatusAsync(Guid taskId, string status)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"api/tasks/{taskId}", new
            {
                status
            }, JsonOptions);

            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Создаёт задачу проекта. Доступно руководителю, администратору,
    /// директору и ответственному в проекте; срок задаётся числом суток.
    /// </summary>
    public async Task<(bool Ok, string? Error)> CreateTaskAsync(
        Guid projectId,
        string title,
        string? description,
        Guid? assigneeId,
        int durationDays)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("api/tasks", new
            {
                projectId,
                title,
                description,
                assigneeId,
                durationDays
            }, JsonOptions);

            if (resp.IsSuccessStatusCode)
            {
                return (true, null);
            }

            var error = await resp.Content.ReadAsStringAsync();
            return (false, $"HTTP {(int)resp.StatusCode}: {error}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}