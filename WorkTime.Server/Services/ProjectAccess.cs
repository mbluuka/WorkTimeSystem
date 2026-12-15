using WorkTime.Server.Models;

namespace WorkTime.Server.Services;

/// <summary>
/// Единые правила доступа к проектам и задачам.
/// Иерархия: Director (всё) → Admin (всё) → Manager проекта → Ответственный
/// в проекте → Участник проекта.
/// </summary>
public static class ProjectAccess
{
    /// <summary>Виден ли проект пользователю (жёсткая привязка участников).</summary>
    public static bool CanViewProject(Project project, Guid userId, string? role)
    {
        if (Roles.IsAdmin(role))
            return true;

        if (project.ManagerId == userId)
            return true;

        // Проект без участников — общий, доступен всем.
        if (project.Members.Count == 0)
            return true;

        return project.Members.Any(m => m.UserId == userId);
    }

    public static bool IsProjectManager(Project project, Guid userId, string? role) =>
        Roles.IsAdmin(role) || project.ManagerId == userId;

    public static ProjectMember? FindMember(Project project, Guid userId) =>
        project.Members.FirstOrDefault(m => m.UserId == userId);

    /// <summary>Роль пользователя в проекте: Manager / Responsible / Member.</summary>
    public static string GetProjectRole(Project project, Guid userId, string? role)
    {
        if (IsProjectManager(project, userId, role))
            return "Manager";

        return FindMember(project, userId)?.ProjectRole == ProjectMemberRole.Responsible
            ? "Responsible"
            : "Member";
    }

    /// <summary>
    /// Может ли пользователь создавать/менять задачи проекта.
    /// Руководитель проекта, ответственный в проекте, Admin и Director.
    /// </summary>
    public static bool CanManageTasks(Project project, Guid userId, string? role)
    {
        if (IsProjectManager(project, userId, role))
            return true;

        return FindMember(project, userId)?.ProjectRole == ProjectMemberRole.Responsible;
    }

    /// <summary>
    /// Может ли пользователь учитывать время по задаче: назначенный исполнитель,
    /// участник задачи, ответственный, руководитель проекта, Admin/Director.
    /// Задача без исполнителей и участников доступна любому участнику проекта.
    /// </summary>
    public static bool CanTrackTask(ProjectTask task, Project project, Guid userId, string? role)
    {
        if (Roles.IsAdmin(role))
            return true;

        if (CanManageTasks(project, userId, role))
            return true;

        if (task.AssigneeId.HasValue && task.AssigneeId.Value == userId)
            return true;

        if (task.Members.Count > 0)
            return task.Members.Any(m => m.UserId == userId);

        if (task.AssigneeId.HasValue)
            return false;

        return CanViewProject(project, userId, role);
    }

    /// <summary>
    /// Может ли пользователь редактировать подзадачи задачи: автор записи,
    /// исполнитель задачи, ответственный или руководитель проекта.
    /// </summary>
    public static bool CanEditSubtask(
        TaskSubtask subtask,
        ProjectTask task,
        Project project,
        Guid userId,
        string? role)
    {
        if (subtask.UserId == userId)
            return true;

        return CanTrackTask(task, project, userId, role);
    }
}
