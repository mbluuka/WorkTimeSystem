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
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Количество явно добавленных участников. 0 означает, что проект
    /// доступен всем сотрудникам (жёсткая привязка не задана).
    /// </summary>
    public int MemberCount { get; set; }
}

/// <summary>
/// Добавление пользователя в проект (только Admin).
/// </summary>
public class AddProjectMemberRequest
{
    public Guid UserId { get; set; }
}

/// <summary>
/// Участник проекта с данными пользователя для отображения в админке.
/// </summary>
public class ProjectMemberResponse
{
    public Guid UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? FullName { get; set; }
    public string Role { get; set; } = "Employee";
}
