using System.Security.Claims;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using WorkTime.Server.Data;
using WorkTime.Server.DTOs;
using WorkTime.Server.Models;
using WorkTime.Server.Services;

namespace WorkTime.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ReportsController : ControllerBase
{
    private readonly WorkTimeDbContext _dbContext;
    private readonly ILogger<ReportsController> _logger;

    public ReportsController(WorkTimeDbContext dbContext, ILogger<ReportsController> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    [HttpGet("summary")]
    public async Task<ActionResult<ReportSummaryResponse>> GetSummary(
        [FromQuery] Guid userId,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        if (!CanAccessData(currentUserId, currentRole, userId))
            return Forbid();

        (from, to) = (UtcDates.EnsureUtc(from), UtcDates.EnsureUtc(to));

        var events = await _dbContext.WorkEvents
            .AsNoTracking()
            .Where(w => w.UserId == userId && w.Timestamp >= from && w.Timestamp <= to)
            .OrderBy(w => w.Timestamp)
            .ToListAsync();

        var summary = BuildSummary(userId, events, from, to);
        await SaveReportAsync(userId, from, to, "summary", summary);

        return Ok(summary);
    }

    [HttpGet("team")]
    public async Task<ActionResult<TeamReportResponse>> GetTeamReport(
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] Guid? projectId = null,
        [FromQuery] string? period = null)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        if (!Roles.IsManager(currentRole))
            return Forbid();

        (from, to) = (UtcDates.EnsureUtc(from), UtcDates.EnsureUtc(to));

        IQueryable<User> usersQuery = Roles.IsAdmin(currentRole)
            ? _dbContext.Users.AsNoTracking()
            : _dbContext.Users.AsNoTracking().Where(u => u.Role == Roles.Employee || u.Role == Roles.Manager);

        var users = await usersQuery.ToListAsync();
        var teamSummaries = new List<EmployeeSummary>();
        long totalTeamMinutes = 0;

        foreach (var user in users)
        {
            var events = await _dbContext.WorkEvents
                .AsNoTracking()
                .Where(w => w.UserId == user.Id && w.Timestamp >= from && w.Timestamp <= to)
                .OrderBy(w => w.Timestamp)
                .ToListAsync();

            var userSummary = BuildSummary(user.Id, events, from, to);

            teamSummaries.Add(new EmployeeSummary
            {
                UserId = user.Id,
                UserName = user.Email,
                TotalWorkMinutes = userSummary.TotalWorkMinutes,
                TotalBreakMinutes = userSummary.TotalBreakMinutes,
                DaysWorked = userSummary.Days.Count
            });

            totalTeamMinutes += userSummary.TotalWorkMinutes;
        }

        var response = new TeamReportResponse
        {
            From = from,
            To = to,
            Employees = teamSummaries,
            TotalTeamMinutes = totalTeamMinutes
        };

        await SaveReportAsync(currentUserId, from, to, "team", response);

        return Ok(response);
    }

    // Сводный отчёт по команде с группировкой по проектам (FR14)
    [HttpGet("team/by-project")]
    public async Task<ActionResult<TeamReportByProjectResponse>> GetTeamReportByProject(
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] Guid? projectId = null)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        if (!Roles.IsManager(currentRole))
            return Forbid();

        (from, to) = (UtcDates.EnsureUtc(from), UtcDates.EnsureUtc(to));

        IQueryable<User> usersQuery = Roles.IsAdmin(currentRole)
            ? _dbContext.Users.AsNoTracking()
            : _dbContext.Users.AsNoTracking().Where(u => u.Role == Roles.Employee || u.Role == Roles.Manager);

        var users = await usersQuery.ToListAsync();
        var userIds = users.Select(u => u.Id).ToList();
        var userNameById = users.ToDictionary(u => u.Id, u => u.Email);

        var eventsQuery = _dbContext.WorkEvents
            .AsNoTracking()
            .Where(w => userIds.Contains(w.UserId) && w.Timestamp >= from && w.Timestamp <= to);

        if (projectId.HasValue)
            eventsQuery = eventsQuery.Where(w => w.ProjectId == projectId.Value);

        var events = await eventsQuery
            .OrderBy(w => w.Timestamp)
            .ToListAsync();

        var projectIds = events
            .Where(e => e.ProjectId.HasValue)
            .Select(e => e.ProjectId!.Value)
            .Distinct()
            .ToList();

        var projectNameById = await _dbContext.Projects
            .AsNoTracking()
            .Where(p => projectIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name);

        // События без проекта выделены в отдельную строку «Без проекта»,
        // чтобы сумма по строкам совпадала с итогом команды.
        var groups = events
            .GroupBy(e => e.ProjectId ?? Guid.Empty)
            .OrderByDescending(g => g.Count())
            .ToList();

        var projectSummaries = new List<ProjectSummary>();
        long totalTeamMinutes = 0;

        foreach (var group in groups)
        {
            var projectSummary = new ProjectSummary
            {
                ProjectId = group.Key,
                ProjectName = group.Key == Guid.Empty
                    ? "Без проекта"
                    : projectNameById.GetValueOrDefault(group.Key, "Без проекта"),
                EmployeeCount = group.Select(e => e.UserId).Distinct().Count()
            };

            foreach (var userGroup in group.GroupBy(e => e.UserId))
            {
                var userSummary = BuildSummary(userGroup.Key, userGroup.ToList(), from, to);

                projectSummary.Employees.Add(new EmployeeSummary
                {
                    UserId = userGroup.Key,
                    UserName = userNameById.GetValueOrDefault(userGroup.Key),
                    TotalWorkMinutes = userSummary.TotalWorkMinutes,
                    TotalBreakMinutes = userSummary.TotalBreakMinutes,
                    DaysWorked = userSummary.Days.Count
                });

                projectSummary.TotalWorkMinutes += userSummary.TotalWorkMinutes;
                projectSummary.TotalBreakMinutes += userSummary.TotalBreakMinutes;
            }

            projectSummaries.Add(projectSummary);
            totalTeamMinutes += projectSummary.TotalWorkMinutes;
        }

        var response = new TeamReportByProjectResponse
        {
            From = from,
            To = to,
            Projects = projectSummaries,
            TotalTeamMinutes = totalTeamMinutes
        };

        await SaveReportAsync(currentUserId, from, to, "team-by-project", response);

        return Ok(response);
    }

    /// <summary>
    /// Отчёт по задачам (FR14): сколько времени ушло на каждую задачу
    /// за период. Учитывает и таймер (WorkEvent с TaskId), и ручные
    /// записи из подзадач. Manager видит свои проекты, Admin/Director — все.
    /// </summary>
    [HttpGet("tasks")]
    public async Task<ActionResult<TaskReportResponse>> GetTaskReport(
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] Guid? projectId = null)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        // Отчёт по задачам доступен руководителям, Admin/Director и
        // ответственным в проекте (они отвечают за выполнение задач).
        var isPrivileged = Roles.IsManager(currentRole);

        (from, to) = (UtcDates.EnsureUtc(from), UtcDates.EnsureUtc(to));

        IQueryable<Project> projectQuery = _dbContext.Projects.AsNoTracking().Include(p => p.Members);

        if (!isPrivileged)
        {
            projectQuery = projectQuery.Where(p =>
                p.ManagerId == currentUserId ||
                p.Members.Any(m => m.UserId == currentUserId &&
                                   m.ProjectRole == ProjectMemberRole.Responsible));
        }

        if (projectId.HasValue)
            projectQuery = projectQuery.Where(p => p.Id == projectId.Value);

        var projects = await projectQuery.ToListAsync();

        if (!isPrivileged && projects.Count == 0)
            return Forbid();

        var projectIds = projects.Select(p => p.Id).ToList();
        var projectNameById = projects.ToDictionary(p => p.Id, p => p.Name);

        var tasks = await _dbContext.ProjectTasks
            .AsNoTracking()
            .Include(t => t.Assignee)
            .Where(t => projectIds.Contains(t.ProjectId))
            .OrderBy(t => t.DueDate)
            .ToListAsync();

        var taskIds = tasks.Select(t => t.Id).ToList();

        var events = await _dbContext.WorkEvents
            .AsNoTracking()
            .Where(e => e.TaskId.HasValue &&
                        taskIds.Contains(e.TaskId.Value) &&
                        e.Timestamp >= from && e.Timestamp <= to)
            .OrderBy(e => e.Timestamp)
            .ToListAsync();

        var subtasks = await _dbContext.TaskSubtasks
            .AsNoTracking()
            .Where(s => taskIds.Contains(s.TaskId) &&
                        s.CreatedAt >= from && s.CreatedAt <= to)
            .ToListAsync();

        var users = await _dbContext.Users
            .AsNoTracking()
            .ToDictionaryAsync(u => u.Id, u => u.FullName ?? u.Email);

        var trackedByTaskUser = ComputeTrackedByTaskAndUser(events);

        var taskSummaries = new List<TaskSummary>();
        long totalTracked = 0;
        long totalSubtask = 0;

        foreach (var task in tasks)
        {
            var taskEvents = trackedByTaskUser
                .Where(kv => kv.Key.TaskId == task.Id)
                .ToList();

            var taskSubtasks = subtasks.Where(s => s.TaskId == task.Id).ToList();

            var tracked = taskEvents.Sum(kv => kv.Value);
            var subtaskMinutes = taskSubtasks.Sum(s => (long)s.MinutesSpent);

            // Задачи без активности в периоде не показываем, чтобы отчёт был по факту.
            if (tracked == 0 && subtaskMinutes == 0 && taskSubtasks.Count == 0)
                continue;

            var summary = new TaskSummary
            {
                TaskId = task.Id,
                ProjectId = task.ProjectId,
                ProjectName = projectNameById.GetValueOrDefault(task.ProjectId),
                Title = task.Title,
                Status = task.Status.ToString(),
                AssigneeName = task.Assignee?.FullName ?? task.Assignee?.Email,
                StartDate = task.StartDate,
                DueDate = task.DueDate,
                TrackedMinutes = tracked,
                SubtaskMinutes = subtaskMinutes,
                SubtaskCount = taskSubtasks.Count
            };

            var userIds = taskEvents.Select(kv => kv.Key.UserId)
                .Concat(taskSubtasks.Select(s => s.UserId))
                .Distinct();

            foreach (var id in userIds)
            {
                summary.Employees.Add(new EmployeeSummary
                {
                    UserId = id,
                    UserName = users.GetValueOrDefault(id),
                    TotalWorkMinutes = taskEvents.Where(kv => kv.Key.UserId == id).Sum(kv => kv.Value),
                    TotalBreakMinutes = taskSubtasks.Where(s => s.UserId == id).Sum(s => (long)s.MinutesSpent),
                    DaysWorked = 0
                });
            }

            taskSummaries.Add(summary);
            totalTracked += tracked;
            totalSubtask += subtaskMinutes;
        }

        var response = new TaskReportResponse
        {
            From = from,
            To = to,
            Tasks = taskSummaries,
            TotalTrackedMinutes = totalTracked,
            TotalSubtaskMinutes = totalSubtask
        };

        await SaveReportAsync(currentUserId, from, to, "tasks", response);

        return Ok(response);
    }

    [HttpGet("export/pdf")]
    public async Task<IActionResult> ExportPdf(
        [FromQuery] Guid userId,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        // PDF-отчёт — привилегия администратора/директора (расширенный экспорт:
        // POST /export/pdf). Обычный пользователь скачивает только XLSX.
        if (!Roles.IsAdmin(currentRole))
            return Forbid();

        (from, to) = (UtcDates.EnsureUtc(from), UtcDates.EnsureUtc(to));

        var events = await _dbContext.WorkEvents
            .AsNoTracking()
            .Where(w => w.UserId == userId && w.Timestamp >= from && w.Timestamp <= to)
            .OrderBy(w => w.Timestamp)
            .ToListAsync();

        var summary = BuildSummary(userId, events, from, to);
        var user = await _dbContext.Users.FindAsync(userId);

        QuestPDF.Settings.License = LicenseType.Community;

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(2, Unit.Centimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontSize(12));

                page.Header()
                    .Text("WorkTime — Отчёт о рабочем времени")
                    .SemiBold().FontSize(20).FontColor(Colors.Blue.Medium);

                page.Content()
                    .PaddingVertical(1, Unit.Centimetre)
                    .Column(col =>
                    {
                        col.Spacing(10);

                        col.Item().Text($"Пользователь: {user?.FullName ?? user?.Email ?? "Неизвестно"}").FontSize(14).Bold();
                        col.Item().Text($"Период: {from:dd.MM.yyyy} — {to:dd.MM.yyyy}").FontSize(12).FontColor(Colors.Grey.Medium);

                        col.Item().Text($"Часов отработано: {summary.TotalWorkHours}").FontSize(13);
                        col.Item().Text($"Минут перерывов: {summary.TotalBreakMinutes}").FontSize(13);
                        col.Item().Text($"Осталось до 8ч: {summary.RemainingMinutes} мин").FontSize(13);
                        col.Item().Text($"Дней отработано: {summary.Days.Count}").FontSize(13);

                        col.Item().PaddingTop(10).Text("Детализация по дням").FontSize(14).Bold();

                        if (summary.Days.Count == 0)
                        {
                            col.Item().Text("Нет данных за выбранный период").FontColor(Colors.Grey.Medium);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.RelativeColumn(2);
                                    c.RelativeColumn(2);
                                    c.RelativeColumn(2);
                                    c.RelativeColumn(2);
                                    c.RelativeColumn(2);
                                });

                                table.Header(header =>
                                {
                                    header.Cell().Text("Дата").Bold().FontColor(Colors.White);
                                    header.Cell().Text("Начало").Bold().FontColor(Colors.White);
                                    header.Cell().Text("Конец").Bold().FontColor(Colors.White);
                                    header.Cell().Text("Работа (мин)").Bold().FontColor(Colors.White);
                                    header.Cell().Text("Перерыв (мин)").Bold().FontColor(Colors.White);

                                    header.Cell().Background(Colors.Blue.Medium).Padding(5);
                                    header.Cell().Background(Colors.Blue.Medium).Padding(5);
                                    header.Cell().Background(Colors.Blue.Medium).Padding(5);
                                    header.Cell().Background(Colors.Blue.Medium).Padding(5);
                                    header.Cell().Background(Colors.Blue.Medium).Padding(5);
                                });

                                foreach (var day in summary.Days)
                                {
                                    table.Cell().Text(day.Date.ToString("dd.MM.yyyy"));
                                    table.Cell().Text(day.StartWork?.ToString("HH:mm") ?? "—");
                                    table.Cell().Text(day.EndWork?.ToString("HH:mm") ?? "—");
                                    table.Cell().Text(day.WorkMinutes.ToString());
                                    table.Cell().Text(day.BreakMinutes.ToString());
                                }
                            });
                        }
                    });

                page.Footer()
                    .AlignCenter()
                    .Text(x =>
                    {
                        x.Span("Страница ");
                        x.CurrentPageNumber();
                    });
            });
        });

        var pdfBytes = document.GeneratePdf();
        var now = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var fileName = $"report_{userId:D}_{now}.pdf";

        return File(pdfBytes, "application/pdf", fileName);
    }

    [HttpGet("export/xlsx")]
    public async Task<IActionResult> ExportXlsx(
        [FromQuery] Guid userId,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        if (!CanAccessData(currentUserId, currentRole, userId))
            return Forbid();

        (from, to) = (UtcDates.EnsureUtc(from), UtcDates.EnsureUtc(to));

        var events = await _dbContext.WorkEvents
            .AsNoTracking()
            .Where(w => w.UserId == userId && w.Timestamp >= from && w.Timestamp <= to)
            .OrderBy(w => w.Timestamp)
            .ToListAsync();

        var summary = BuildSummary(userId, events, from, to);
        var user = await _dbContext.Users.FindAsync(userId);

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Отчёт");

        ws.Cell(1, 1).Value = "WorkTime — Отчёт о рабочем времени";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 16;
        ws.Cell(1, 1).Style.Font.FontColor = XLColor.Blue;
        ws.Range(1, 1, 1, 5).Merge();

        ws.Cell(2, 1).Value = "Пользователь:";
        ws.Cell(2, 2).Value = user?.FullName ?? user?.Email ?? "Неизвестно";
        ws.Cell(3, 1).Value = "Период:";
        ws.Cell(3, 2).Value = $"{from:dd.MM.yyyy} — {to:dd.MM.yyyy}";

        ws.Cell(5, 1).Value = "Показатель";
        ws.Cell(5, 2).Value = "Значение";
        ws.Range(5, 1, 5, 2).Style.Font.Bold = true;
        ws.Range(5, 1, 5, 2).Style.Fill.BackgroundColor = XLColor.Blue;
        ws.Range(5, 1, 5, 2).Style.Font.FontColor = XLColor.White;

        ws.Cell(6, 1).Value = "Часов отработано";
        ws.Cell(6, 2).Value = summary.TotalWorkHours;
        ws.Cell(7, 1).Value = "Минут перерывов";
        ws.Cell(7, 2).Value = summary.TotalBreakMinutes;
        ws.Cell(8, 1).Value = "Осталось до 8ч";
        ws.Cell(8, 2).Value = summary.RemainingMinutes;
        ws.Cell(9, 1).Value = "Дней отработано";
        ws.Cell(9, 2).Value = summary.Days.Count;

        ws.Cell(11, 1).Value = "Детализация по дням";
        ws.Cell(11, 1).Style.Font.Bold = true;
        ws.Cell(11, 1).Style.Font.FontSize = 14;

        ws.Cell(12, 1).Value = "Дата";
        ws.Cell(12, 2).Value = "Начало";
        ws.Cell(12, 3).Value = "Конец";
        ws.Cell(12, 4).Value = "Работа (мин)";
        ws.Cell(12, 5).Value = "Перерыв (мин)";
        ws.Range(12, 1, 12, 5).Style.Font.Bold = true;
        ws.Range(12, 1, 12, 5).Style.Fill.BackgroundColor = XLColor.Blue;
        ws.Range(12, 1, 12, 5).Style.Font.FontColor = XLColor.White;

        int row = 13;
        foreach (var day in summary.Days)
        {
            ws.Cell(row, 1).Value = day.Date.ToString("dd.MM.yyyy");
            ws.Cell(row, 2).Value = day.StartWork?.ToString("HH:mm") ?? "—";
            ws.Cell(row, 3).Value = day.EndWork?.ToString("HH:mm") ?? "—";
            ws.Cell(row, 4).Value = day.WorkMinutes;
            ws.Cell(row, 5).Value = day.BreakMinutes;
            row++;
        }

        ws.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        var now = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var fileName = $"report_{userId:D}_{now}.xlsx";

        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    /// <summary>
    /// Расширенный экспорт PDF (только Admin). Позволяет выбрать диапазон
    /// дат, пользователей и проекты. Отчёт группируется по пользователям,
    /// внутри — по проектам.
    /// </summary>
    [HttpPost("export/pdf")]
    public async Task<IActionResult> ExportPdfAdmin([FromBody] ReportExportRequest req)
    {
        if (!TryGetCurrentUser(out _, out var currentRole))
            return Unauthorized();

        // Расширенный сводный экспорт — привилегия администратора/директора.
        if (!Roles.IsAdmin(currentRole))
            return Forbid();

        var fromUtc = UtcDates.EnsureUtc(req.From);
        var toUtc = UtcDates.EnsureUtc(req.To);

        var eventsQuery = _dbContext.WorkEvents
            .AsNoTracking()
            .Where(w => w.Timestamp >= fromUtc && w.Timestamp <= toUtc);

        if (req.UserIds != null && req.UserIds.Any())
            eventsQuery = eventsQuery.Where(w => req.UserIds.Contains(w.UserId));

        if (req.ProjectIds != null && req.ProjectIds.Any())
            eventsQuery = eventsQuery.Where(w => w.ProjectId.HasValue && req.ProjectIds.Contains(w.ProjectId.Value));

        var events = await eventsQuery.OrderBy(w => w.UserId).ThenBy(w => w.Timestamp).ToListAsync();

        var userIds = events.Select(e => e.UserId).Distinct().ToList();
        var users = await _dbContext.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName ?? u.Email);

        var projectIds = events.Where(e => e.ProjectId.HasValue).Select(e => e.ProjectId!.Value).Distinct().ToList();
        var projects = projectIds.Any()
            ? await _dbContext.Projects
                .AsNoTracking()
                .Where(p => projectIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name)
            : new Dictionary<Guid, string>();

        QuestPDF.Settings.License = LicenseType.Community;

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(2, Unit.Centimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontSize(10));

                page.Header()
                    .Text("WorkTime — Сводный отчёт рабочего времени")
                    .SemiBold().FontSize(18).FontColor(Colors.Blue.Medium);

                page.Content()
                    .PaddingVertical(0.5f, Unit.Centimetre)
                    .Column(col =>
                    {
                        col.Spacing(8);

                        col.Item().Text($"Период: {req.From:dd.MM.yyyy} — {req.To:dd.MM.yyyy}").FontSize(12).Bold();
                        col.Item().Text($"Всего сотрудников: {userIds.Count}").FontSize(11);
                        col.Item().Text($"Всего записей: {events.Count}").FontSize(11);

                        // Группировка по пользователям
                        foreach (var userGroup in events.GroupBy(e => e.UserId))
                        {
                            var userName = users.GetValueOrDefault(userGroup.Key, "Неизвестно");
                            var userEvents = userGroup.ToList();
                            var summary = BuildSummary(userGroup.Key, userEvents, fromUtc, toUtc);

                            col.Item().PaddingTop(8).Text(userName).FontSize(13).Bold().FontColor(Colors.Blue.Darken2);
                            col.Item().Text($"  Отработано: {summary.TotalWorkHours} ч | Перерывы: {summary.TotalBreakMinutes} мин | Дней: {summary.Days.Count}").FontSize(10);

                            // Группировка по проектам внутри пользователя
                            var byProject = userEvents
                                .GroupBy(e => e.ProjectId ?? Guid.Empty)
                                .OrderByDescending(g => g.Count())
                                .ToList();

                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.RelativeColumn(3);
                                    c.RelativeColumn(2);
                                    c.RelativeColumn(2);
                                });

                                table.Header(header =>
                                {
                                    header.Cell().Text("Проект").Bold().FontColor(Colors.White);
                                    header.Cell().Text("Работа (мин)").Bold().FontColor(Colors.White);
                                    header.Cell().Text("Перерывы (мин)").Bold().FontColor(Colors.White);

                                    header.Cell().Background(Colors.Blue.Medium).Padding(4);
                                    header.Cell().Background(Colors.Blue.Medium).Padding(4);
                                    header.Cell().Background(Colors.Blue.Medium).Padding(4);
                                });

                                foreach (var projGroup in byProject)
                                {
                                    var projectName = projGroup.Key == Guid.Empty
                                        ? "Без проекта"
                                        : projects.GetValueOrDefault(projGroup.Key, "Без проекта");
                                    var projEvents = projGroup.ToList();
                                    var projSummary = BuildSummary(userGroup.Key, projEvents, fromUtc, toUtc);

                                    table.Cell().Padding(3).Text(projectName);
                                    table.Cell().Padding(3).Text(projSummary.TotalWorkMinutes.ToString());
                                    table.Cell().Padding(3).Text(projSummary.TotalBreakMinutes.ToString());
                                }
                            });
                        }
                    });

                page.Footer()
                    .AlignCenter()
                    .Text(x =>
                    {
                        x.Span("Страница ");
                        x.CurrentPageNumber();
                    });
            });
        });

        var pdfBytes = document.GeneratePdf();
        var now = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var fileName = $"team_report_{now}.pdf";

        return File(pdfBytes, "application/pdf", fileName);
    }

    // --- Helpers ---

    private bool TryGetCurrentUser(out Guid userId, out string role)
    {
        userId = Guid.Empty;
        role = "Employee";

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdClaim, out userId))
            return false;

        role = User.FindFirstValue(ClaimTypes.Role) ?? "Employee";
        return true;
    }

    private static bool CanAccessData(Guid currentUserId, string currentRole, Guid targetUserId)
    {
        return Roles.IsManager(currentRole) || currentUserId == targetUserId;
    }

    /// <summary>
    /// Время таймера по паре (задача, сотрудник): интервалы
    /// StartWork/EndBreak → StartBreak/EndWork. Незакрытый интервал
    /// считается до текущего момента.
    /// </summary>
    private static Dictionary<(Guid TaskId, Guid UserId), long> ComputeTrackedByTaskAndUser(
        List<WorkEvent> events)
    {
        var result = new Dictionary<(Guid, Guid), long>();

        foreach (var group in events
                     .Where(e => e.TaskId.HasValue)
                     .GroupBy(e => (TaskId: e.TaskId!.Value, e.UserId)))
        {
            DateTime? runningSince = null;
            long minutes = 0;

            foreach (var ev in group.OrderBy(e => e.Timestamp))
            {
                var isStart = ev.Type is WorkEventType.StartWork or WorkEventType.EndBreak;
                var isStop = ev.Type is WorkEventType.StartBreak or WorkEventType.EndWork;

                if (isStart && runningSince is null)
                    runningSince = ev.Timestamp;
                else if (isStop && runningSince is not null)
                {
                    minutes += (long)Math.Max(0, (ev.Timestamp - runningSince.Value).TotalMinutes);
                    runningSince = null;
                }
            }

            if (runningSince is not null)
                minutes += (long)Math.Max(0, (DateTime.UtcNow - runningSince.Value).TotalMinutes);

            result[group.Key] = minutes;
        }

        return result;
    }

    private ReportSummaryResponse BuildSummary(Guid userId, List<WorkEvent> events, DateTime from, DateTime to)
    {
        var days = new List<DaySummary>();
        long totalWorkMinutes = 0;
        long totalBreakMinutes = 0;

        var groupedByDate = events.GroupBy(w => w.Timestamp.Date).ToList();

        foreach (var dateGroup in groupedByDate)
        {
            var daySummary = new DaySummary { Date = dateGroup.Key };
            WorkEvent? startWork = null;
            WorkEvent? endWork = null;
            WorkEvent? startBreak = null;
            WorkEvent? endBreak = null;

            foreach (var ev in dateGroup.OrderBy(e => e.Timestamp))
            {
                switch (ev.Type)
                {
                    case WorkEventType.StartWork:
                        if (startWork == null) startWork = ev;
                        break;
                    case WorkEventType.EndWork:
                        endWork = ev;
                        break;
                    case WorkEventType.StartBreak:
                        startBreak = ev;
                        break;
                    case WorkEventType.EndBreak:
                        endBreak = ev;
                        break;
                }
            }

            daySummary.StartWork = startWork?.Timestamp;
            daySummary.EndWork = endWork?.Timestamp;

            if (startWork != null && endWork != null)
            {
                var workMinutes = (long)(endWork.Timestamp - startWork.Timestamp).TotalMinutes;
                daySummary.WorkMinutes = workMinutes;
                totalWorkMinutes += workMinutes;
            }

            if (startBreak != null && endBreak != null)
            {
                var breakMinutes = (long)(endBreak.Timestamp - startBreak.Timestamp).TotalMinutes;
                daySummary.BreakMinutes = breakMinutes;
                totalBreakMinutes += breakMinutes;
            }

            days.Add(daySummary);
        }

        return new ReportSummaryResponse
        {
            UserId = userId,
            From = from,
            To = to,
            TotalWorkMinutes = totalWorkMinutes,
            TotalBreakMinutes = totalBreakMinutes,
            Days = days
        };
    }

    private async Task SaveReportAsync(Guid userId, DateTime from, DateTime to, string type, object data)
    {
        try
        {
            var json = JsonSerializer.Serialize(data);

            var existing = await _dbContext.Reports
                .FirstOrDefaultAsync(r => r.UserId == userId &&
                    r.PeriodStart.Date == from.Date &&
                    r.PeriodEnd.Date == to.Date &&
                    r.ReportType == type);

            if (existing != null)
            {
                existing.DataJson = json;
                _dbContext.Reports.Update(existing);
            }
            else
            {
                var report = new Report
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    PeriodStart = from,
                    PeriodEnd = to,
                    ReportType = type,
                    DataJson = json,
                    CreatedAt = DateTime.UtcNow
                };
                _dbContext.Reports.Add(report);
            }

            await _dbContext.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save report for user {UserId}", userId);
        }
    }
}
