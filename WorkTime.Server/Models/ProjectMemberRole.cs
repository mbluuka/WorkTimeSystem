namespace WorkTime.Server.Models;

/// <summary>
/// Роль пользователя внутри проекта.
/// Responsible — ответственный: создаёт задачи проекта и назначает
/// исполнителей (при этом сам тоже может выполнять задачи).
/// </summary>
public enum ProjectMemberRole
{
    Member,
    Responsible
}
