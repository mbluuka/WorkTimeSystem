namespace WorkTime.Server.Services;

/// <summary>
/// Нормализация дат, пришедших извне (query string, тело запроса), к UTC.
///
/// Колонки <c>timestamp with time zone</c> в PostgreSQL принимают от Npgsql только
/// значения с <see cref="DateTimeKind.Utc"/>. ASP.NET разбирает дату без зоны
/// ("2026-12-01", "2026-12-01T10:00") как <see cref="DateTimeKind.Unspecified"/>,
/// из-за чего запрос падал с:
/// "Cannot write DateTime with Kind=Unspecified to PostgreSQL type 'timestamp with time zone'".
/// </summary>
public static class UtcDates
{
    /// <summary>
    /// Приводит дату к UTC. Значения без зоны считаются уже UTC: сервер не знает
    /// часового пояса клиента, а клиенты (PWA, Desktop, Console, Mobile) шлют ISO 8601
    /// с суффиксом Z, так что незазонное значение — это либо дата периода, либо UTC.
    /// </summary>
    public static DateTime EnsureUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
            _ => value.ToUniversalTime()
        };

    /// <summary>То же для необязательной даты.</summary>
    public static DateTime? EnsureUtc(DateTime? value) =>
        value.HasValue ? EnsureUtc(value.Value) : null;
}