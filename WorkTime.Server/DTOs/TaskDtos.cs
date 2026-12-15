using WorkTime.Server.Models;

namespace WorkTime.Server.DTOs;

public class CreateTaskRequest
{
    public Guid? ProjectId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Ответственный задачи. null — задача в общем пуле проекта.</summary>
    public Guid? AssigneeId { get; set; }

    /// <summary>
    /// Участники задачи (несколько исполнителей). Должны быть участниками
    /// проекта. Ответственный добавляется в список автоматически.
    /// </summary>
    public List<Guid>? MemberIds { get; set; }

    /// <summary>Начало срока. Если не задано — текущий момент.</summary>
    public DateTime? StartDate { get; set; }

    /// <summary>Плановое завершение. Обязательно, создатель указывает число суток/месяцев.</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>Альтернатива DueDate: срок в сутках от начала.</summary>
    public int? DurationDays { get; set; }
}

public class UpdateTaskRequest
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public Guid? AssigneeId { get; set; }
    public bool ClearAssignee { get; set; }

    /// <summary>Новый список участников задачи. null — не менять.</summary>
    public List<Guid>? MemberIds { get; set; }

    public ProjectTaskStatus? Status { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? DueDate { get; set; }
}

public class ProjectTaskResponse
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string? ProjectName { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid? AssigneeId { get; set; }
    public string? AssigneeName { get; set; }
    public Guid CreatedById { get; set; }
    public string? CreatedByName { get; set; }
    public ProjectTaskStatus Status { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime DueDate { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Время по таймеру (события WorkEvent с этой задачей), минуты.</summary>
    public long TrackedMinutes { get; set; }

    /// <summary>Сумма минут, внесённых вручную через подзадачи.</summary>
    public long SubtaskMinutes { get; set; }

    public int SubtaskCount { get; set; }

    /// <summary>Участники задачи (исполнители).</summary>
    public List<TaskMemberResponse> Members { get; set; } = new();

    /// <summary>Может ли текущий пользователь запускать/паузить таймер по задаче.</summary>
    public bool CanTrack { get; set; }

    /// <summary>Может ли текущий пользователь изменять/удалять задачу.</summary>
    public bool CanManage { get; set; }
}

/// <summary>Участник задачи для отображения в интерфейсе.</summary>
public class TaskMemberResponse
{
    public Guid UserId { get; set; }
    public string? FullName { get; set; }
    public string? Email { get; set; }

    /// <summary>Является ли участник ответственным по задаче.</summary>
    public bool IsResponsible { get; set; }
}

public class CreateSubtaskRequest
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int MinutesSpent { get; set; }
    public bool IsCompleted { get; set; } = true;
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

public class UpdateSubtaskRequest
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public int? MinutesSpent { get; set; }
    public bool? IsCompleted { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

public class TaskSubtaskResponse
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public Guid UserId { get; set; }
    public string? UserName { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int MinutesSpent { get; set; }
    public bool IsCompleted { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Задача с проектом — для экрана «Мои задачи».</summary>
public class MyTaskResponse : ProjectTaskResponse
{
    public string ProjectRole { get; set; } = "Member";
}
