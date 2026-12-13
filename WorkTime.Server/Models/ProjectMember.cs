namespace WorkTime.Server.Models;

/// <summary>
/// Привязка пользователя к проекту. Руководитель проекта (Manager) назначает
/// ответственных, ответственные — рабочих. Участник с ролью Responsible
/// может создавать задачи проекта.
/// </summary>
public class ProjectMember
{
    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }

    public Guid UserId { get; set; }
    public User? User { get; set; }

    public ProjectMemberRole ProjectRole { get; set; } = ProjectMemberRole.Member;
}
