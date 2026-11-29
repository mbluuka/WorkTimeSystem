namespace WorkTime.Server.DTOs;

/// <summary>
/// Расширенный запрос на экспорт отчёта (Admin). Позволяет выбрать
/// диапазон дат, конкретных пользователей и проекты.
/// </summary>
public class ReportExportRequest
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }

    /// <summary>
    /// Если пусто или null — все пользователи.
    /// </summary>
    public List<Guid>? UserIds { get; set; }

    /// <summary>
    /// Если пусто или null — все проекты (включая записи без проекта).
    /// </summary>
    public List<Guid>? ProjectIds { get; set; }
}
