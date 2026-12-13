using WorkTime.Server.Models;

namespace WorkTime.Server.DTOs;

public class WorkEventResponse
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public Guid DeviceId { get; set; }

    public WorkEventType Type { get; set; }

    public DateTime Timestamp { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? SyncedAt { get; set; }
    public DateTime? ServerReceivedAt { get; set; }
    public long? ServerOrder { get; set; }

    // Проект, к которому относится событие
    public Guid? ProjectId { get; set; }

    // Задача, на которую учитывается время
    public Guid? TaskId { get; set; }

    public string? TaskTitle { get; set; }

    // Имя пользователя для AdminView (FR10)
    public string? UserName { get; set; }
}