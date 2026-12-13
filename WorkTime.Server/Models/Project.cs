namespace WorkTime.Server.Models;

public class Project
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public Guid ManagerId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public User? Manager { get; set; }

    /// <summary>
    /// Пользователи, явно добавленные в этот проект (FR10).
    /// Если список пуст — проект доступен всем сотрудникам.
    /// </summary>
    public ICollection<ProjectMember> Members { get; set; } = new List<ProjectMember>();

    public ICollection<TimeEntry> TimeEntries { get; set; } = new List<TimeEntry>();

    /// <summary>Задачи проекта — единица учёта времени.</summary>
    public ICollection<ProjectTask> Tasks { get; set; } = new List<ProjectTask>();
}
