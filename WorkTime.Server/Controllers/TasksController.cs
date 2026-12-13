using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkTime.Server.Data;
using WorkTime.Server.DTOs;
using WorkTime.Server.Models;
using WorkTime.Server.Services;

namespace WorkTime.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class TasksController : ControllerBase
{
    private readonly WorkTimeDbContext _dbContext;
    private readonly ILogger<TasksController> _logger;

    public TasksController(WorkTimeDbContext dbContext, ILogger<TasksController> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    // ============================================================
    // МОИ ЗАДАЧИ
    // ============================================================

    /// <summary>
    /// Задачи, доступные текущему пользователю: назначенные на него,
    /// задачи общего пула его проектов, а также все задачи проектов,
    /// где он ответственный или руководитель.
    /// </summary>
    [HttpGet("my")]
    public async Task<ActionResult<IEnumerable<MyTaskResponse>>> GetMyTasks(
        [FromQuery] Guid? projectId = null)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var projects = await _dbContext.Projects
            .AsNoTracking()
            .Include(p => p.Members)
            .ToListAsync();

        var accessible = projects
            .Where(p => ProjectAccess.CanViewProject(p, userId, role))
            .Where(p => !projectId.HasValue || p.Id == projectId.Value)
            .ToList();

        var projectIds = accessible.Select(p => p.Id).ToList();
        var projectById = accessible.ToDictionary(p => p.Id);

        var tasks = await _dbContext.ProjectTasks
            .AsNoTracking()
            .Include(t => t.Assignee)
            .Include(t => t.CreatedBy)
            .Include(t => t.Subtasks)
            .Where(t => projectIds.Contains(t.ProjectId))
            .OrderBy(t => t.DueDate)
            .ToListAsync();

        var tracked = await GetTrackedMinutesAsync(tasks.Select(t => t.Id).ToList());

        var result = new List<MyTaskResponse>();

        foreach (var task in tasks)
        {
            var project = projectById[task.ProjectId];
            var canManage = ProjectAccess.CanManageTasks(project, userId, role);

            // Участник видит только назначенные на него задачи и общий пул;
            // ответственный/руководитель — все задачи проекта.
            var isMine = task.AssigneeId == userId;
            var isPool = !task.AssigneeId.HasValue;

            if (!canManage && !isMine && !isPool)
                continue;

            var response = new MyTaskResponse
            {
                ProjectRole = ProjectAccess.GetProjectRole(project, userId, role)
            };

            FillResponse(response, task, project, tracked, canManage,
                ProjectAccess.CanTrackTask(task, project, userId, role));

            result.Add(response);
        }

        return Ok(result);
    }

    // ============================================================
    // ЗАДАЧИ ПРОЕКТА
    // ============================================================

    [HttpGet("project/{projectId:guid}")]
    public async Task<ActionResult<IEnumerable<ProjectTaskResponse>>> GetProjectTasks(Guid projectId)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var project = await LoadProjectAsync(projectId);
        if (project is null)
            return NotFound(new { message = "Project not found." });

        if (!ProjectAccess.CanViewProject(project, userId, role))
            return Forbid();

        var tasks = await _dbContext.ProjectTasks
            .AsNoTracking()
            .Include(t => t.Assignee)
            .Include(t => t.CreatedBy)
            .Include(t => t.Subtasks)
            .Where(t => t.ProjectId == projectId)
            .OrderBy(t => t.DueDate)
            .ToListAsync();

        var tracked = await GetTrackedMinutesAsync(tasks.Select(t => t.Id).ToList());
        var canManage = ProjectAccess.CanManageTasks(project, userId, role);

        var result = tasks
            .Where(t => canManage ||
                        t.AssigneeId == userId ||
                        !t.AssigneeId.HasValue ||
                        ProjectAccess.CanTrackTask(t, project, userId, role))
            .Select(t =>
            {
                var dto = new ProjectTaskResponse();
                FillResponse(dto, t, project, tracked, canManage,
                    ProjectAccess.CanTrackTask(t, project, userId, role));
                return dto;
            })
            .ToList();

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProjectTaskResponse>> GetById(Guid id)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var task = await _dbContext.ProjectTasks
            .AsNoTracking()
            .Include(t => t.Assignee)
            .Include(t => t.CreatedBy)
            .Include(t => t.Subtasks)
            .FirstOrDefaultAsync(t => t.Id == id);

        if (task is null)
            return NotFound(new { message = "Task not found." });

        var project = await LoadProjectAsync(task.ProjectId);
        if (project is null)
            return NotFound(new { message = "Project not found." });

        if (!ProjectAccess.CanViewProject(project, userId, role))
            return Forbid();

        var tracked = await GetTrackedMinutesAsync(new List<Guid> { task.Id });
        var canManage = ProjectAccess.CanManageTasks(project, userId, role);

        var dto = new ProjectTaskResponse();
        FillResponse(dto, task, project, tracked, canManage,
            ProjectAccess.CanTrackTask(task, project, userId, role));

        return Ok(dto);
    }

    // ============================================================
    // СОЗДАНИЕ / ИЗМЕНЕНИЕ / УДАЛЕНИЕ
    // ============================================================

    [HttpPost]
    public async Task<ActionResult<ProjectTaskResponse>> Create([FromBody] CreateTaskRequest req)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        if (!req.ProjectId.HasValue)
            return BadRequest(new { message = "ProjectId is required." });

        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { message = "Task title is required." });

        var project = await LoadProjectAsync(req.ProjectId.Value);
        if (project is null)
            return NotFound(new { message = "Project not found." });

        if (!ProjectAccess.CanManageTasks(project, userId, role))
            return Forbid();

        var start = req.StartDate.HasValue ? EnsureUtc(req.StartDate.Value) : DateTime.UtcNow;

        DateTime due;
        if (req.DueDate.HasValue)
        {
            due = EnsureUtc(req.DueDate.Value);
        }
        else if (req.DurationDays.HasValue && req.DurationDays.Value > 0)
        {
            due = start.AddDays(req.DurationDays.Value);
        }
        else
        {
            return BadRequest(new { message = "Укажите срок задачи: DueDate или DurationDays." });
        }

        if (due <= start)
            return BadRequest(new { message = "Срок задачи должен быть позже даты начала." });

        var assigneeError = await ValidateAssigneeAsync(project, req.AssigneeId);
        if (assigneeError is not null)
            return BadRequest(new { message = assigneeError });

        var task = new ProjectTask
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Title = req.Title.Trim(),
            Description = req.Description,
            AssigneeId = req.AssigneeId,
            CreatedById = userId,
            Status = ProjectTaskStatus.New,
            StartDate = start,
            DueDate = due,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _dbContext.ProjectTasks.Add(task);
        await _dbContext.SaveChangesAsync();

        var tracked = new Dictionary<Guid, long>();
        var dto = new ProjectTaskResponse();
        FillResponse(dto, task, project, tracked, true,
            ProjectAccess.CanTrackTask(task, project, userId, role));

        return CreatedAtAction(nameof(GetById), new { id = task.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProjectTaskResponse>> Update(Guid id, [FromBody] UpdateTaskRequest req)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var task = await _dbContext.ProjectTasks
            .Include(t => t.Assignee)
            .Include(t => t.CreatedBy)
            .Include(t => t.Subtasks)
            .FirstOrDefaultAsync(t => t.Id == id);

        if (task is null)
            return NotFound(new { message = "Task not found." });

        var project = await LoadProjectAsync(task.ProjectId);
        if (project is null)
            return NotFound(new { message = "Project not found." });

        // Исполнитель (или участник общего пула задач) может менять только
        // статус своей задачи; состав задачи правит ответственный/руководитель.
        // Проверка идёт по CanTrackTask, а не по AssigneeId: задача без
        // исполнителя доступна всем участникам проекта и тоже требует права
        // на паузу/завершение.
        var canManage = ProjectAccess.CanManageTasks(project, userId, role);
        var canTrack = ProjectAccess.CanTrackTask(task, project, userId, role);

        if (!canManage && !canTrack)
            return Forbid();

        if (canManage)
        {
            if (!string.IsNullOrWhiteSpace(req.Title))
                task.Title = req.Title.Trim();

            if (req.Description != null)
                task.Description = req.Description;

            if (req.ClearAssignee)
            {
                task.AssigneeId = null;
            }
            else if (req.AssigneeId.HasValue && req.AssigneeId != task.AssigneeId)
            {
                var assigneeError = await ValidateAssigneeAsync(project, req.AssigneeId);
                if (assigneeError is not null)
                    return BadRequest(new { message = assigneeError });

                task.AssigneeId = req.AssigneeId;
            }

            if (req.StartDate.HasValue)
                task.StartDate = EnsureUtc(req.StartDate.Value);

            if (req.DueDate.HasValue)
                task.DueDate = EnsureUtc(req.DueDate.Value);

            if (task.DueDate <= task.StartDate)
                return BadRequest(new { message = "Срок задачи должен быть позже даты начала." });
        }

        if (req.Status.HasValue)
            task.Status = req.Status.Value;

        task.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        var tracked = await GetTrackedMinutesAsync(new List<Guid> { task.Id });
        var dto = new ProjectTaskResponse();
        FillResponse(dto, task, project, tracked, canManage,
            ProjectAccess.CanTrackTask(task, project, userId, role));

        return Ok(dto);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var task = await _dbContext.ProjectTasks.FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return NotFound();

        var project = await LoadProjectAsync(task.ProjectId);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.CanManageTasks(project, userId, role))
            return Forbid();

        _dbContext.ProjectTasks.Remove(task);

        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Failed to delete task {TaskId}", id);
            return BadRequest(new { message = "Не удалось удалить задачу: есть связанные записи." });
        }

        return NoContent();
    }

    // ============================================================
    // ПОДЗАДАЧИ (записи о выполненной работе)
    // ============================================================

    [HttpGet("{id:guid}/subtasks")]
    public async Task<ActionResult<IEnumerable<TaskSubtaskResponse>>> GetSubtasks(Guid id)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var task = await _dbContext.ProjectTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return NotFound();

        var project = await LoadProjectAsync(task.ProjectId);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.CanViewProject(project, userId, role))
            return Forbid();

        var subtasks = await _dbContext.TaskSubtasks
            .AsNoTracking()
            .Include(s => s.User)
            .Where(s => s.TaskId == id)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync();

        return Ok(subtasks.Select(ToResponse));
    }

    [HttpPost("{id:guid}/subtasks")]
    public async Task<ActionResult<TaskSubtaskResponse>> AddSubtask(Guid id, [FromBody] CreateSubtaskRequest req)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { message = "Subtask title is required." });

        var task = await _dbContext.ProjectTasks.FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return NotFound();

        var project = await LoadProjectAsync(task.ProjectId);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.CanTrackTask(task, project, userId, role))
            return Forbid();

        var subtask = new TaskSubtask
        {
            Id = Guid.NewGuid(),
            TaskId = task.Id,
            UserId = userId,
            Title = req.Title.Trim(),
            Description = req.Description,
            MinutesSpent = Math.Max(0, req.MinutesSpent),
            IsCompleted = req.IsCompleted,
            StartedAt = req.StartedAt.HasValue ? EnsureUtc(req.StartedAt.Value) : null,
            EndedAt = req.EndedAt.HasValue ? EnsureUtc(req.EndedAt.Value) : null,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // Если время не указано явно, но известны границы — считаем по ним.
        if (subtask.MinutesSpent == 0 &&
            subtask.StartedAt.HasValue && subtask.EndedAt.HasValue &&
            subtask.EndedAt.Value > subtask.StartedAt.Value)
        {
            subtask.MinutesSpent = (int)(subtask.EndedAt.Value - subtask.StartedAt.Value).TotalMinutes;
        }

        _dbContext.TaskSubtasks.Add(subtask);
        await _dbContext.SaveChangesAsync();

        var user = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        subtask.User = user;

        return Ok(ToResponse(subtask));
    }

    [HttpPut("{id:guid}/subtasks/{subtaskId:guid}")]
    public async Task<ActionResult<TaskSubtaskResponse>> UpdateSubtask(
        Guid id, Guid subtaskId, [FromBody] UpdateSubtaskRequest req)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var subtask = await _dbContext.TaskSubtasks.FirstOrDefaultAsync(s => s.Id == subtaskId && s.TaskId == id);
        if (subtask is null)
            return NotFound();

        var task = await _dbContext.ProjectTasks.FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return NotFound();

        var project = await LoadProjectAsync(task.ProjectId);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.CanEditSubtask(subtask, task, project, userId, role))
            return Forbid();

        if (!string.IsNullOrWhiteSpace(req.Title))
            subtask.Title = req.Title.Trim();
        if (req.Description != null)
            subtask.Description = req.Description;
        if (req.MinutesSpent.HasValue)
            subtask.MinutesSpent = Math.Max(0, req.MinutesSpent.Value);
        if (req.IsCompleted.HasValue)
            subtask.IsCompleted = req.IsCompleted.Value;
        if (req.StartedAt.HasValue)
            subtask.StartedAt = EnsureUtc(req.StartedAt.Value);
        if (req.EndedAt.HasValue)
            subtask.EndedAt = EnsureUtc(req.EndedAt.Value);

        subtask.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        subtask.User = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == subtask.UserId);

        return Ok(ToResponse(subtask));
    }

    [HttpDelete("{id:guid}/subtasks/{subtaskId:guid}")]
    public async Task<IActionResult> DeleteSubtask(Guid id, Guid subtaskId)
    {
        if (!TryGetCurrentUser(out var userId, out var role))
            return Unauthorized();

        var subtask = await _dbContext.TaskSubtasks.FirstOrDefaultAsync(s => s.Id == subtaskId && s.TaskId == id);
        if (subtask is null)
            return NotFound();

        var task = await _dbContext.ProjectTasks.FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
            return NotFound();

        var project = await LoadProjectAsync(task.ProjectId);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.CanEditSubtask(subtask, task, project, userId, role))
            return Forbid();

        _dbContext.TaskSubtasks.Remove(subtask);
        await _dbContext.SaveChangesAsync();

        return NoContent();
    }

    // ============================================================
    // HELPERS
    // ============================================================

    private bool TryGetCurrentUser(out Guid userId, out string role)
    {
        userId = Guid.Empty;
        role = Roles.Employee;

        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out userId))
            return false;

        role = User.FindFirstValue(ClaimTypes.Role) ?? Roles.Employee;
        return true;
    }

    private async Task<Project?> LoadProjectAsync(Guid projectId)
    {
        return await _dbContext.Projects
            .AsNoTracking()
            .Include(p => p.Members)
            .FirstOrDefaultAsync(p => p.Id == projectId);
    }

    private async Task<string?> ValidateAssigneeAsync(Project project, Guid? assigneeId)
    {
        if (!assigneeId.HasValue)
            return null;

        var exists = await _dbContext.Users.AnyAsync(u => u.Id == assigneeId.Value);
        if (!exists)
            return "Исполнитель не найден.";

        if (project.ManagerId == assigneeId.Value)
            return null;

        var isMember = project.Members.Any(m => m.UserId == assigneeId.Value);
        if (!isMember && project.Members.Count > 0)
            return "Исполнитель должен быть участником проекта.";

        return null;
    }

    /// <summary>
    /// Суммарное время таймера по задачам: интервалы между StartWork/EndBreak
    /// и StartBreak/EndWork, сгруппированные по задаче.
    /// </summary>
    private async Task<Dictionary<Guid, long>> GetTrackedMinutesAsync(List<Guid> taskIds)
    {
        if (taskIds.Count == 0)
            return new Dictionary<Guid, long>();

        var events = await _dbContext.WorkEvents
            .AsNoTracking()
            .Where(e => e.TaskId.HasValue && taskIds.Contains(e.TaskId.Value))
            .OrderBy(e => e.Timestamp)
            .ToListAsync();

        var result = new Dictionary<Guid, long>();

        foreach (var group in events.GroupBy(e => new { e.TaskId, e.UserId }))
        {
            DateTime? runningSince = null;
            long minutes = 0;

            foreach (var ev in group.OrderBy(e => e.Timestamp))
            {
                var isStart = ev.Type is WorkEventType.StartWork or WorkEventType.EndBreak;
                var isStop = ev.Type is WorkEventType.StartBreak or WorkEventType.EndWork;

                if (isStart && runningSince is null)
                {
                    runningSince = ev.Timestamp;
                }
                else if (isStop && runningSince is not null)
                {
                    minutes += (long)Math.Max(0, (ev.Timestamp - runningSince.Value).TotalMinutes);
                    runningSince = null;
                }
            }

            // Незакрытый интервал считаем до текущего момента.
            if (runningSince is not null)
                minutes += (long)Math.Max(0, (DateTime.UtcNow - runningSince.Value).TotalMinutes);

            var taskId = group.Key.TaskId!.Value;
            result[taskId] = result.GetValueOrDefault(taskId) + minutes;
        }

        return result;
    }

    private static void FillResponse(
        ProjectTaskResponse dto,
        ProjectTask task,
        Project project,
        Dictionary<Guid, long> tracked,
        bool canManage,
        bool canTrack)
    {
        dto.Id = task.Id;
        dto.ProjectId = task.ProjectId;
        dto.ProjectName = project.Name;
        dto.Title = task.Title;
        dto.Description = task.Description;
        dto.AssigneeId = task.AssigneeId;
        dto.AssigneeName = task.Assignee?.FullName ?? task.Assignee?.Email;
        dto.CreatedById = task.CreatedById;
        dto.CreatedByName = task.CreatedBy?.FullName ?? task.CreatedBy?.Email;
        dto.Status = task.Status;
        dto.StartDate = task.StartDate;
        dto.DueDate = task.DueDate;
        dto.CreatedAt = task.CreatedAt;
        dto.UpdatedAt = task.UpdatedAt;
        dto.TrackedMinutes = tracked.GetValueOrDefault(task.Id);
        dto.SubtaskMinutes = task.Subtasks?.Sum(s => (long)s.MinutesSpent) ?? 0;
        dto.SubtaskCount = task.Subtasks?.Count ?? 0;
        dto.CanManage = canManage;
        dto.CanTrack = canTrack;
    }

    private static TaskSubtaskResponse ToResponse(TaskSubtask subtask)
    {
        return new TaskSubtaskResponse
        {
            Id = subtask.Id,
            TaskId = subtask.TaskId,
            UserId = subtask.UserId,
            UserName = subtask.User?.FullName ?? subtask.User?.Email,
            Title = subtask.Title,
            Description = subtask.Description,
            MinutesSpent = subtask.MinutesSpent,
            IsCompleted = subtask.IsCompleted,
            StartedAt = subtask.StartedAt,
            EndedAt = subtask.EndedAt,
            CreatedAt = subtask.CreatedAt,
            UpdatedAt = subtask.UpdatedAt
        };
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();
}
