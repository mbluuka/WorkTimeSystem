using Microsoft.EntityFrameworkCore;
using WorkTime.Server.Data;
using WorkTime.Server.Models;

namespace WorkTime.Server.Services;

public static class DbSeeder
{
    // Seed проверяется по email, а не «есть ли вообще пользователи»:
    // так добавление нового seed-аккаунта не требует чистой базы.
    public static async Task SeedAsync(WorkTimeDbContext db)
    {
        var director = await EnsureUserAsync(db, "director@worktime.local", "director",
            "Директор (суперпользователь)", "Director@123", Roles.Director);

        var admin = await EnsureUserAsync(db, "admin@worktime.local", "admin",
            "Администратор системы", "Admin@123", Roles.Admin);

        var manager = await EnsureUserAsync(db, "manager@worktime.local", "manager",
            "Руководитель отдела", "Manager@123", Roles.Manager);

        var employee = await EnsureUserAsync(db, "employee@worktime.local", "employee",
            "Тестовый сотрудник (ответственный)", "Employee@123", Roles.Employee);

        var worker = await EnsureUserAsync(db, "worker@worktime.local", "worker",
            "Рабочий сотрудник", "Worker@123", Roles.Employee);

        await EnsureDeviceAsync(db, director.Id, "Director Device (Windows)", "Windows");
        await EnsureDeviceAsync(db, admin.Id, "Admin Device (Windows)", "Windows");
        await EnsureDeviceAsync(db, manager.Id, "Manager Device (Windows)", "Windows");
        await EnsureDeviceAsync(db, employee.Id, "Test Device (Windows)", "Windows");
        await EnsureDeviceAsync(db, worker.Id, "Worker Device (Windows)", "Windows");

        // Проекты нужны, чтобы сводный отчёт по проектам (FR14) был проверяем сразу после запуска.
        var internalProject = await EnsureProjectAsync(db, "Внутренние процессы", "Администрирование и поддержка", admin.Id);
        var mobileProject = await EnsureProjectAsync(db, "Разработка мобильного клиента", "Flutter-приложение для Android", manager.Id);
        var redOsProject = await EnsureProjectAsync(db, "Десктоп для RED OS", "Avalonia-клиент под отечественные ОС", manager.Id);

        // Жёсткая привязка сотрудников к проектам. Ответственный (employee)
        // создаёт задачи и назначает исполнителей, включая себя.
        await EnsureProjectMemberAsync(db, internalProject.Id, admin.Id, ProjectMemberRole.Member);
        await EnsureProjectMemberAsync(db, mobileProject.Id, employee.Id, ProjectMemberRole.Responsible);
        await EnsureProjectMemberAsync(db, mobileProject.Id, worker.Id, ProjectMemberRole.Member);
        await EnsureProjectMemberAsync(db, mobileProject.Id, manager.Id, ProjectMemberRole.Member);
        await EnsureProjectMemberAsync(db, redOsProject.Id, employee.Id, ProjectMemberRole.Responsible);
        await EnsureProjectMemberAsync(db, redOsProject.Id, worker.Id, ProjectMemberRole.Member);
        await EnsureProjectMemberAsync(db, redOsProject.Id, manager.Id, ProjectMemberRole.Member);

        // Задачи с разными сроками — от нескольких дней до нескольких месяцев.
        var syncTask = await EnsureTaskAsync(db, mobileProject.Id, "Синхронизация офлайн-очереди",
            "Push/pull синхронизация событий при возврате сети.", employee.Id, employee.Id,
            ProjectTaskStatus.InProgress, -3, 30);

        var loginTask = await EnsureTaskAsync(db, mobileProject.Id, "Экран входа в мобильном клиенте",
            "JWT-авторизация, выбор сервера, сохранение сессии.", worker.Id, employee.Id,
            ProjectTaskStatus.New, -1, 14);

        var redOsTask = await EnsureTaskAsync(db, redOsProject.Id, "Публикация клиента для RED OS",
            "Self-contained сборка linux-x64 и проверка запуска.", worker.Id, employee.Id,
            ProjectTaskStatus.New, 0, 60);

        await EnsureTaskAsync(db, internalProject.Id, "Ревизия журнала аудита",
            "Проверить полноту и читаемость записей аудита.", admin.Id, admin.Id,
            ProjectTaskStatus.New, 0, 7);

        // Пример записи о выполненной работе (подзадача с описанием и временем).
        await EnsureSubtaskAsync(db, syncTask.Id, employee.Id, "Разбор конфликтов DeviceSeq",
            "Проверил сценарий повторной отправки, добавил тест на дубликаты.", 90);

        await EnsureSubtaskAsync(db, loginTask.Id, worker.Id, "Вёрстка формы входа",
            "Сверстал экран, добавил валидацию email и вывод ошибок сервера.", 45);

        // Демонстрационные интервалы работы по задаче (для отчёта по задачам).
        await EnsureWorkEventAsync(db, employee.Id, syncTask.ProjectId, syncTask.Id, -2, 9, 0, 10, 30);
        await EnsureWorkEventAsync(db, worker.Id, loginTask.ProjectId, loginTask.Id, -1, 10, 0, 11, 15);

        Console.WriteLine("[Seed] Director: director@worktime.local / Director@123");
        Console.WriteLine("[Seed] Admin: admin@worktime.local / Admin@123");
        Console.WriteLine("[Seed] Manager: manager@worktime.local / Manager@123");
        Console.WriteLine("[Seed] Employee (ответственный): employee@worktime.local / Employee@123");
        Console.WriteLine("[Seed] Worker: worker@worktime.local / Worker@123");
    }

    private static async Task<User> EnsureUserAsync(
        WorkTimeDbContext db,
        string email,
        string name,
        string fullName,
        string password,
        string role)
    {
        var existing = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (existing is not null)
            return existing;

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            Name = name,
            FullName = fullName,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            Role = role,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();

        return user;
    }

    private static async Task EnsureDeviceAsync(
        WorkTimeDbContext db,
        Guid userId,
        string deviceName,
        string platform)
    {
        var exists = await db.Devices.AnyAsync(d => d.UserId == userId && d.Name == deviceName);
        if (exists)
            return;

        db.Devices.Add(new Device
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = deviceName,
            Platform = platform,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
    }

    private static async Task<Project> EnsureProjectAsync(
        WorkTimeDbContext db,
        string projectName,
        string? description,
        Guid managerId)
    {
        var existing = await db.Projects.FirstOrDefaultAsync(p => p.Name == projectName);
        if (existing is not null)
            return existing;

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = projectName,
            Description = description,
            ManagerId = managerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        db.Projects.Add(project);
        await db.SaveChangesAsync();

        return project;
    }

    private static async Task EnsureProjectMemberAsync(
        WorkTimeDbContext db,
        Guid projectId,
        Guid userId,
        ProjectMemberRole role)
    {
        var existing = await db.ProjectMembers
            .FirstOrDefaultAsync(m => m.ProjectId == projectId && m.UserId == userId);

        if (existing is not null)
        {
            if (existing.ProjectRole != role)
            {
                existing.ProjectRole = role;
                await db.SaveChangesAsync();
            }

            return;
        }

        db.ProjectMembers.Add(new ProjectMember
        {
            ProjectId = projectId,
            UserId = userId,
            ProjectRole = role
        });

        await db.SaveChangesAsync();
    }

    private static async Task<ProjectTask> EnsureTaskAsync(
        WorkTimeDbContext db,
        Guid projectId,
        string title,
        string? description,
        Guid? assigneeId,
        Guid createdById,
        ProjectTaskStatus status,
        int startOffsetDays,
        int durationDays)
    {
        var existing = await db.ProjectTasks
            .FirstOrDefaultAsync(t => t.ProjectId == projectId && t.Title == title);

        if (existing is not null)
            return existing;

        var start = DateTime.UtcNow.Date.AddDays(startOffsetDays);

        var task = new ProjectTask
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Title = title,
            Description = description,
            AssigneeId = assigneeId,
            CreatedById = createdById,
            Status = status,
            StartDate = start,
            DueDate = start.AddDays(durationDays),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        db.ProjectTasks.Add(task);
        await db.SaveChangesAsync();

        return task;
    }

    private static async Task EnsureSubtaskAsync(
        WorkTimeDbContext db,
        Guid taskId,
        Guid userId,
        string title,
        string? description,
        int minutes)
    {
        var exists = await db.TaskSubtasks
            .AnyAsync(s => s.TaskId == taskId && s.Title == title);

        if (exists)
            return;

        db.TaskSubtasks.Add(new TaskSubtask
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            UserId = userId,
            Title = title,
            Description = description,
            MinutesSpent = minutes,
            IsCompleted = true,
            StartedAt = DateTime.UtcNow.AddDays(-1).AddMinutes(-minutes),
            EndedAt = DateTime.UtcNow.AddDays(-1),
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            UpdatedAt = DateTime.UtcNow.AddDays(-1)
        });

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Пара событий «начало работы — конец работы» по задаче.
    /// Идемпотентно: повторный запуск не создаёт дубликатов.
    /// </summary>
    private static async Task EnsureWorkEventAsync(
        WorkTimeDbContext db,
        Guid userId,
        Guid projectId,
        Guid taskId,
        int dayOffset,
        int startHour,
        int startMinute,
        int endHour,
        int endMinute)
    {
        var start = DateTime.UtcNow.Date.AddDays(dayOffset).AddHours(startHour).AddMinutes(startMinute);
        var end = DateTime.UtcNow.Date.AddDays(dayOffset).AddHours(endHour).AddMinutes(endMinute);

        var exists = await db.WorkEvents.AnyAsync(e =>
            e.UserId == userId && e.TaskId == taskId && e.Timestamp == start);

        if (exists)
            return;

        var device = await db.Devices.FirstOrDefaultAsync(d => d.UserId == userId);
        if (device is null)
            return;

        db.WorkEvents.AddRange(
            new WorkEvent
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                DeviceId = device.Id,
                Type = WorkEventType.StartWork,
                Timestamp = start,
                CreatedAt = start,
                SyncedAt = DateTime.UtcNow,
                ServerReceivedAt = DateTime.UtcNow,
                DeviceSeq = 1,
                ProjectId = projectId,
                TaskId = taskId
            },
            new WorkEvent
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                DeviceId = device.Id,
                Type = WorkEventType.EndWork,
                Timestamp = end,
                CreatedAt = end,
                SyncedAt = DateTime.UtcNow,
                ServerReceivedAt = DateTime.UtcNow,
                DeviceSeq = 2,
                ProjectId = projectId,
                TaskId = taskId
            });

        await db.SaveChangesAsync();
    }
}
