namespace WorkTime.Server.Models;

/// <summary>
/// Состояние задачи проекта. Учёт времени теперь ведётся по задачам,
/// поэтому статус отражает, работает ли кто-то над задачей сейчас.
/// </summary>
public enum ProjectTaskStatus
{
    New,
    InProgress,
    Paused,
    Done,
    Cancelled
}
