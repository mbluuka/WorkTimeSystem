using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WorkTime.Server.Controllers;
using WorkTime.Server.Data;
using WorkTime.Server.DTOs;
using WorkTime.Server.Models;
using WorkTime.Server.Services;
using Xunit;

namespace WorkTime.Server.Tests;

/// <summary>
/// Роль Director (суперпользователь) и учёт времени по задачам:
/// ответственный создаёт задачи, рабочий только выполняет доступные ему.
/// </summary>
public class TasksAndRolesTests
{
    private static WorkTimeDbContext CreateInMemoryDb(string dbName)
    {
        var options = new DbContextOptionsBuilder<WorkTimeDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        return new WorkTimeDbContext(options);
    }

    private static void Auth(ControllerBase controller, Guid userId, string role)
    {
        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Role, role)
            },
            authenticationType: "Test");

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
    }

    private static User MakeUser(string email, string role) => new()
    {
        Id = Guid.NewGuid(),
        Email = email,
        Name = email.Split('@')[0],
        FullName = email,
        Role = role,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static Project MakeProject(Guid managerId) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Тестовый проект",
        ManagerId = managerId,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    // ============================================================
    // Роль Director
    // ============================================================

    [Fact]
    public void Director_HasAdminAndManagerRights()
    {
        Assert.True(Roles.IsDirector("Director"));
        Assert.True(Roles.IsAdmin("Director"));
        Assert.True(Roles.IsManager("Director"));
        Assert.True(Roles.IsValid("Director"));
    }

    [Fact]
    public void Employee_IsNotAdminOrManager()
    {
        Assert.False(Roles.IsAdmin("Employee"));
        Assert.False(Roles.IsManager("Employee"));
    }

    [Fact]
    public void Director_CanEditAnyPeriod()
    {
        var guard = new PeriodEditGuard(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        Assert.Null(guard.CheckEdit("Director", DateTime.UtcNow.AddDays(-400)));
        Assert.Null(guard.CheckEdit("Admin", DateTime.UtcNow.AddDays(-400)));
        Assert.NotNull(guard.CheckEdit("Employee", DateTime.UtcNow));
    }

    // ============================================================
    // Проектные роли
    // ============================================================

    [Fact]
    public void Responsible_CanManageTasks_MemberCannot()
    {
        var manager = MakeUser("manager@t.local", Roles.Manager);
        var responsible = MakeUser("resp@t.local", Roles.Employee);
        var worker = MakeUser("worker@t.local", Roles.Employee);

        var project = MakeProject(manager.Id);
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = responsible.Id,
            ProjectRole = ProjectMemberRole.Responsible
        });
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        Assert.True(ProjectAccess.CanManageTasks(project, responsible.Id, Roles.Employee));
        Assert.False(ProjectAccess.CanManageTasks(project, worker.Id, Roles.Employee));
        Assert.True(ProjectAccess.CanManageTasks(project, manager.Id, Roles.Manager));
        Assert.True(ProjectAccess.CanManageTasks(project, Guid.NewGuid(), Roles.Director));
    }

    [Fact]
    public void Assignee_And_Pool_AreTrackable_OthersAreNot()
    {
        var manager = MakeUser("manager2@t.local", Roles.Manager);
        var worker = MakeUser("worker2@t.local", Roles.Employee);
        var stranger = MakeUser("stranger@t.local", Roles.Employee);

        var project = MakeProject(manager.Id);
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        var assigned = new ProjectTask { Id = Guid.NewGuid(), ProjectId = project.Id, AssigneeId = worker.Id };
        var pool = new ProjectTask { Id = Guid.NewGuid(), ProjectId = project.Id, AssigneeId = null };

        Assert.True(ProjectAccess.CanTrackTask(assigned, project, worker.Id, Roles.Employee));
        Assert.False(ProjectAccess.CanTrackTask(assigned, project, stranger.Id, Roles.Employee));
        Assert.True(ProjectAccess.CanTrackTask(pool, project, worker.Id, Roles.Employee));
        Assert.False(ProjectAccess.CanTrackTask(pool, project, stranger.Id, Roles.Employee));
    }

    // ============================================================
    // TasksController
    // ============================================================

    [Fact]
    public async Task Director_CanCreateTaskInAnyProject()
    {
        var db = CreateInMemoryDb("tasks_director_create");
        var manager = MakeUser("m3@t.local", Roles.Manager);
        var director = MakeUser("d3@t.local", Roles.Director);
        var project = MakeProject(manager.Id);

        await db.Users.AddRangeAsync(manager, director);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, director.Id, Roles.Director);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Задача директора",
            DurationDays = 10
        });

        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        var dto = Assert.IsType<ProjectTaskResponse>(created.Value);
        Assert.Equal("Задача директора", dto.Title);
        Assert.True(dto.DueDate > dto.StartDate);
    }

    [Fact]
    public async Task Worker_CannotCreateTask()
    {
        var db = CreateInMemoryDb("tasks_worker_forbid");
        var manager = MakeUser("m4@t.local", Roles.Manager);
        var worker = MakeUser("w4@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        await db.Users.AddRangeAsync(manager, worker);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, worker.Id, Roles.Employee);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Нельзя",
            DurationDays = 1
        });

        Assert.IsType<ForbidResult>(result.Result);
    }

    [Fact]
    public async Task Task_RequiresDueDateOrDuration()
    {
        var db = CreateInMemoryDb("tasks_no_due");
        var manager = MakeUser("m5@t.local", Roles.Manager);
        var project = MakeProject(manager.Id);

        await db.Users.AddAsync(manager);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Без срока"
        });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task Assignee_CanAddSubtaskWithTimeAndDescription()
    {
        var db = CreateInMemoryDb("tasks_subtask");
        var manager = MakeUser("m6@t.local", Roles.Manager);
        var worker = MakeUser("w6@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        var task = new ProjectTask
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Title = "Задача",
            CreatedById = manager.Id,
            AssigneeId = worker.Id,
            StartDate = DateTime.UtcNow,
            DueDate = DateTime.UtcNow.AddDays(7),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        await db.Users.AddRangeAsync(manager, worker);
        await db.Projects.AddAsync(project);
        await db.ProjectTasks.AddAsync(task);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, worker.Id, Roles.Employee);

        var result = await controller.AddSubtask(task.Id, new CreateSubtaskRequest
        {
            Title = "Сделал экран",
            Description = "Сверстал форму входа",
            MinutesSpent = 40
        });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<TaskSubtaskResponse>(ok.Value);
        Assert.Equal(40, dto.MinutesSpent);
        Assert.Equal("Сверстал форму входа", dto.Description);
    }

    [Fact]
    public async Task Stranger_CannotAddSubtask()
    {
        var db = CreateInMemoryDb("tasks_subtask_forbid");
        var manager = MakeUser("m7@t.local", Roles.Manager);
        var worker = MakeUser("w7@t.local", Roles.Employee);
        var stranger = MakeUser("s7@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        var task = new ProjectTask
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Title = "Задача",
            CreatedById = manager.Id,
            AssigneeId = worker.Id,
            StartDate = DateTime.UtcNow,
            DueDate = DateTime.UtcNow.AddDays(7),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        await db.Users.AddRangeAsync(manager, worker, stranger);
        await db.Projects.AddAsync(project);
        await db.ProjectTasks.AddAsync(task);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, stranger.Id, Roles.Employee);

        var result = await controller.AddSubtask(task.Id, new CreateSubtaskRequest
        {
            Title = "Чужая работа",
            MinutesSpent = 10
        });

        Assert.IsType<ForbidResult>(result.Result);
    }
}
