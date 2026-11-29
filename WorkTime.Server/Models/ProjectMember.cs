namespace WorkTime.Server.Models;

/// <summary>
/// Привязка пользователя к проекту. Только Admin может добавлять/удалять
/// участников, но Manager (владелец проекта) тоже может просматривать свой
/// список и работать с проектом.
/// </summary>
public class ProjectMember
{
    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }

    public Guid UserId { get; set; }
    public User? User { get; set; }
}
