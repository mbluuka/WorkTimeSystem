namespace WorkTime.Server.Models;

/// <summary>
/// Участник задачи. Руководитель проекта или ответственный добавляет в задачу
/// нескольких исполнителей; ответственный задачи хранится отдельно
/// в <see cref="ProjectTask.AssigneeId"/> и тоже входит в список участников.
/// </summary>
public class TaskMember
{
    public Guid TaskId { get; set; }
    public ProjectTask? Task { get; set; }

    public Guid UserId { get; set; }
    public User? User { get; set; }
}
