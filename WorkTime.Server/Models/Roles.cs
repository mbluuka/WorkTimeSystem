namespace WorkTime.Server.Models;

/// <summary>
/// Имена ролей и единые проверки прав.
/// Director — «суперпользователь»: имеет все права Admin, Manager и Employee.
/// </summary>
public static class Roles
{
    public const string Employee = "Employee";
    public const string Manager = "Manager";
    public const string Admin = "Admin";
    public const string Director = "Director";

    public static bool IsDirector(string? role) =>
        string.Equals(role, Director, StringComparison.OrdinalIgnoreCase);

    /// <summary>Admin или Director: полный административный доступ.</summary>
    public static bool IsAdmin(string? role) =>
        string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase) ||
        IsDirector(role);

    /// <summary>Manager, Admin или Director: доступ к данным команды.</summary>
    public static bool IsManager(string? role) =>
        string.Equals(role, Manager, StringComparison.OrdinalIgnoreCase) ||
        IsAdmin(role);

    public static bool IsValid(string? role) =>
        string.Equals(role, Employee, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, Manager, StringComparison.OrdinalIgnoreCase) ||
        IsAdmin(role);
}
