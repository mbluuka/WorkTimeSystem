namespace WorkTime.Server.Models;

/// <summary>
/// Подзадача / запись о выполненной работе внутри задачи.
/// Содержит описание сделанного и затраченное время, поэтому по задаче
/// видно не только суммарный таймер, но и что именно было сделано.
/// </summary>
public class TaskSubtask
{
    public Guid Id { get; set; }

    public Guid TaskId { get; set; }

    /// <summary>Автор записи (обычно исполнитель задачи).</summary>
    public Guid UserId { get; set; }

    public string Title { get; set; } = string.Empty;

    /// <summary>Что именно сделано — текстовое описание.</summary>
    public string? Description { get; set; }

    /// <summary>Затраченное время в минутах.</summary>
    public int MinutesSpent { get; set; }

    public bool IsCompleted { get; set; }

    public DateTime? StartedAt { get; set; }

    public DateTime? EndedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public ProjectTask? Task { get; set; }

    public User? User { get; set; }
}
