using WorkTime.Server.Models;

namespace WorkTime.Server.DTOs;

public class CreateProjectRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
}

public class UpdateProjectRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
}

public class ProjectResponse
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid ManagerId { get; set; }
    public string? ManagerName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Количество явно добавленных участников. 0 означает, что проект
    /// доступен всем сотрудникам (жёсткая привязка не задана).
    /// </summary>
    public int MemberCount { get; set; }

    /// <summary>Количество задач проекта.</summary>
    public int TaskCount { get; set; }

    /// <summary>Роль текущего пользователя в проекте: Manager/Responsible/Member.</summary>
    public string MyRole { get; set; } = "Member";

    /// <summary>Может ли текущий пользователь создавать задачи в проекте.</summary>
    public bool CanManageTasks { get; set; }
}

/// <summary>
/// Добавление пользователя в проект. Руководитель проекта назначает
/// ответственных; ответственные добавляют рабочих.
/// </summary>
public class AddProjectMemberRequest
{
    public Guid UserId { get; set; }

    public ProjectMemberRole ProjectRole { get; set; } = ProjectMemberRole.Member;
}

/// <summary>
/// Участник проекта с данными пользователя для отображения в интерфейсе.
/// </summary>
public class ProjectMemberResponse
{
    public Guid UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? FullName { get; set; }
    public string Role { get; set; } = "Employee";
    public ProjectMemberRole ProjectRole { get; set; } = ProjectMemberRole.Member;

    /// <summary>Может ли текущий пользователь менять роль этого участника.</summary>
    public bool CanEditRole { get; set; }

    /// <summary>Может ли текущий пользователь управлять составом участников проекта.</summary>
    public bool CanEditMembers { get; set; }
}
