namespace WorkTime.Server.Models;

/// <summary>
/// Задача проекта. Создаётся руководителем проекта или ответственным.
/// Назначается на исполнителя (участника проекта); если исполнитель не задан,
/// задача доступна любому участнику проекта. Срок задаётся создателем задачи
/// в сутках/месяцах через StartDate и DueDate.
/// </summary>
public class ProjectTask
{
    public Guid Id { get; set; }

    public Guid ProjectId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>Исполнитель. null — задача доступна всем участникам проекта.</summary>
    public Guid? AssigneeId { get; set; }

    /// <summary>Кто создал задачу (Manager проекта, ответственный или Admin/Director).</summary>
    public Guid CreatedById { get; set; }

    public ProjectTaskStatus Status { get; set; } = ProjectTaskStatus.New;

    /// <summary>Начало срока задачи.</summary>
    public DateTime StartDate { get; set; }

    /// <summary>Плановое завершение срока задачи.</summary>
    public DateTime DueDate { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Project? Project { get; set; }

    public User? Assignee { get; set; }

    public User? CreatedBy { get; set; }

    /// <summary>
    /// Участники задачи (несколько исполнителей). Пустой список — задача
    /// доступна всем участникам проекта, как и раньше.
    /// </summary>
    public ICollection<TaskMember> Members { get; set; } = new List<TaskMember>();

    public ICollection<TaskSubtask> Subtasks { get; set; } = new List<TaskSubtask>();
}
