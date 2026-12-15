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
    public async Task Director_CanCreateTaskWithMembersInAnyProject()
    {
        var db = CreateInMemoryDb("tasks_director_members");
        var manager = MakeUser("m3b@t.local", Roles.Manager);
        var director = MakeUser("d3b@t.local", Roles.Director);
        var worker = MakeUser("w3b@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        await db.Users.AddRangeAsync(manager, director, worker);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, director.Id, Roles.Director);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Задача директора с составом",
            AssigneeId = worker.Id,
            MemberIds = new List<Guid> { worker.Id, director.Id },
            DurationDays = 14
        });

        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        var dto = Assert.IsType<ProjectTaskResponse>(created.Value);

        Assert.Equal(project.Id, dto.ProjectId);
        Assert.Equal(2, dto.Members.Count);
        Assert.Contains(dto.Members, m => m.UserId == worker.Id && m.IsResponsible);
        Assert.Contains(dto.Members, m => m.UserId == director.Id && !m.IsResponsible);

        var tasks = await controller.GetProjectTasks(project.Id);
        var list = Assert.IsAssignableFrom<IEnumerable<ProjectTaskResponse>>(
            Assert.IsType<OkObjectResult>(tasks.Result).Value).ToList();
        Assert.Single(list);
        Assert.True(list[0].CanManage);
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

    // ============================================================
    // Участники задачи
    // ============================================================

    [Fact]
    public async Task CreateTask_WithMembers_MakesThemTrackable()
    {
        var db = CreateInMemoryDb("tasks_members_create");
        var manager = MakeUser("m8@t.local", Roles.Manager);
        var worker = MakeUser("w8@t.local", Roles.Employee);
        var worker2 = MakeUser("w9@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker2.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        await db.Users.AddRangeAsync(manager, worker, worker2);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Задача с участниками",
            AssigneeId = worker.Id,
            MemberIds = new List<Guid> { worker.Id, worker2.Id },
            DurationDays = 5
        });

        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        var dto = Assert.IsType<ProjectTaskResponse>(created.Value);

        Assert.Equal(2, dto.Members.Count);
        Assert.Contains(dto.Members, m => m.UserId == worker.Id && m.IsResponsible);
        Assert.Contains(dto.Members, m => m.UserId == worker2.Id && !m.IsResponsible);

        var saved = await db.ProjectTasks.Include(t => t.Members).SingleAsync(t => t.Id == dto.Id);
        Assert.Equal(2, saved.Members.Count);
    }

    [Fact]
    public async Task CreateTask_WithForeignMember_IsRejected()
    {
        var db = CreateInMemoryDb("tasks_members_foreign");
        var manager = MakeUser("m10@t.local", Roles.Manager);
        var worker = MakeUser("w10@t.local", Roles.Employee);
        var stranger = MakeUser("s10@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        await db.Users.AddRangeAsync(manager, worker, stranger);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Чужой в задаче",
            MemberIds = new List<Guid> { stranger.Id },
            DurationDays = 3
        });

        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Empty(await db.ProjectTasks.ToListAsync());
        Assert.NotNull(bad.Value);
    }

    [Fact]
    public async Task UpdateTask_ChangingMembers_KeepsOnlyListedOnes()
    {
        var db = CreateInMemoryDb("tasks_members_update");
        var manager = MakeUser("m11@t.local", Roles.Manager);
        var worker = MakeUser("w11@t.local", Roles.Employee);
        var worker2 = MakeUser("w12@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker2.Id,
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

        task.Members.Add(new TaskMember { TaskId = task.Id, UserId = worker.Id });
        task.Members.Add(new TaskMember { TaskId = task.Id, UserId = worker2.Id });

        await db.Users.AddRangeAsync(manager, worker, worker2);
        await db.Projects.AddAsync(project);
        await db.ProjectTasks.AddAsync(task);
        await db.SaveChangesAsync();

        var controller = new TasksController(db, NullLogger<TasksController>.Instance);
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.Update(task.Id, new UpdateTaskRequest
        {
            MemberIds = new List<Guid> { worker.Id }
        });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<ProjectTaskResponse>(ok.Value);
        Assert.Single(dto.Members);
        Assert.Equal(1, await db.TaskMembers.CountAsync(m => m.TaskId == task.Id));
    }

    [Fact]
    public void TaskMember_CanTrackTask_WhileOutsiderCannot()
    {
        var manager = MakeUser("m12@t.local", Roles.Manager);
        var worker = MakeUser("w13@t.local", Roles.Employee);
        var outsider = MakeUser("s12@t.local", Roles.Employee);

        var project = MakeProject(manager.Id);
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = outsider.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        var task = new ProjectTask { Id = Guid.NewGuid(), ProjectId = project.Id, AssigneeId = null };
        task.Members.Add(new TaskMember { TaskId = task.Id, UserId = worker.Id });

        Assert.True(ProjectAccess.CanTrackTask(task, project, worker.Id, Roles.Employee));
        Assert.False(ProjectAccess.CanTrackTask(task, project, outsider.Id, Roles.Employee));
    }

    // ============================================================
    // Участники проекта: нельзя менять собственную роль
    // ============================================================

    [Fact]
    public async Task Responsible_CannotChangeOwnProjectRole()
    {
        var db = CreateInMemoryDb("members_self_role");
        var manager = MakeUser("m13@t.local", Roles.Manager);
        var responsible = MakeUser("r13@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = responsible.Id,
            ProjectRole = ProjectMemberRole.Responsible
        });

        await db.Users.AddRangeAsync(manager, responsible);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, responsible.Id, Roles.Employee);

        var result = await controller.UpdateMemberRole(
            project.Id,
            responsible.Id,
            new AddProjectMemberRequest { UserId = responsible.Id, ProjectRole = ProjectMemberRole.Member });

        Assert.IsType<ForbidResult>(result);
        var saved = await db.ProjectMembers
            .SingleAsync(m => m.ProjectId == project.Id && m.UserId == responsible.Id);
        Assert.Equal(ProjectMemberRole.Responsible, saved.ProjectRole);
    }

    [Fact]
    public async Task Responsible_CanChangeOtherMembersRole()
    {
        var db = CreateInMemoryDb("members_other_role");
        var manager = MakeUser("m14@t.local", Roles.Manager);
        var responsible = MakeUser("r14@t.local", Roles.Employee);
        var worker = MakeUser("w14@t.local", Roles.Employee);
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

        await db.Users.AddRangeAsync(manager, responsible, worker);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, responsible.Id, Roles.Employee);

        var result = await controller.UpdateMemberRole(
            project.Id,
            worker.Id,
            new AddProjectMemberRequest { UserId = worker.Id, ProjectRole = ProjectMemberRole.Responsible });

        Assert.IsType<NoContentResult>(result);
        var saved = await db.ProjectMembers
            .SingleAsync(m => m.ProjectId == project.Id && m.UserId == worker.Id);
        Assert.Equal(ProjectMemberRole.Responsible, saved.ProjectRole);
    }

    [Fact]
    public async Task ProjectManager_CannotChangeOwnProjectRole()
    {
        var db = CreateInMemoryDb("manager_self_role");
        var manager = MakeUser("m15@t.local", Roles.Manager);
        var worker = MakeUser("w15@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = manager.Id,
            ProjectRole = ProjectMemberRole.Member
        });
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        await db.Users.AddRangeAsync(manager, worker);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.UpdateMemberRole(
            project.Id,
            manager.Id,
            new AddProjectMemberRequest { UserId = manager.Id, ProjectRole = ProjectMemberRole.Member });

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task ProjectManager_CannotRemoveHimselfFromProject()
    {
        var db = CreateInMemoryDb("manager_self_remove");
        var manager = MakeUser("m16@t.local", Roles.Manager);
        var worker = MakeUser("w16@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = manager.Id,
            ProjectRole = ProjectMemberRole.Member
        });
        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = worker.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        await db.Users.AddRangeAsync(manager, worker);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.RemoveMember(project.Id, manager.Id);
        Assert.IsType<ForbidResult>(result);
    }

    // ============================================================
    // Состав проекта: только ответственный в этом проекте
    // ============================================================

    [Fact]
    public async Task ProjectManager_CannotManageMembersInProjectWhereHeIsNotResponsible()
    {
        var db = CreateInMemoryDb("members_manager_not_responsible");
        var manager = MakeUser("m20@t.local", Roles.Manager);
        var responsible = MakeUser("r20@t.local", Roles.Employee);
        var worker = MakeUser("w20@t.local", Roles.Employee);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = manager.Id,
            ProjectRole = ProjectMemberRole.Member
        });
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

        await db.Users.AddRangeAsync(manager, responsible, worker);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, manager.Id, Roles.Manager);

        var addResult = await controller.AddMember(project.Id,
            new AddProjectMemberRequest { UserId = worker.Id, ProjectRole = ProjectMemberRole.Responsible });
        var roleResult = await controller.UpdateMemberRole(project.Id, worker.Id,
            new AddProjectMemberRequest { UserId = worker.Id, ProjectRole = ProjectMemberRole.Responsible });
        var removeResult = await controller.RemoveMember(project.Id, worker.Id);

        Assert.IsType<ForbidResult>(addResult);
        Assert.IsType<ForbidResult>(roleResult);
        Assert.IsType<ForbidResult>(removeResult);

        var saved = await db.ProjectMembers
            .SingleAsync(m => m.ProjectId == project.Id && m.UserId == worker.Id);
        Assert.Equal(ProjectMemberRole.Member, saved.ProjectRole);
    }

    [Fact]
    public async Task ProjectResponsible_CanManageMembersInHisProject()
    {
        var db = CreateInMemoryDb("members_responsible_ok");
        var manager = MakeUser("m21@t.local", Roles.Manager);
        var responsible = MakeUser("r21@t.local", Roles.Employee);
        var worker = MakeUser("w21@t.local", Roles.Employee);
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

        await db.Users.AddRangeAsync(manager, responsible, worker);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, responsible.Id, Roles.Employee);

        var addResult = await controller.AddMember(project.Id,
            new AddProjectMemberRequest { UserId = worker.Id, ProjectRole = ProjectMemberRole.Responsible });

        Assert.IsType<NoContentResult>(addResult);

        var members = await controller.GetMembers(project.Id);
        var dto = Assert.IsType<OkObjectResult>(members.Result);
        var list = Assert.IsAssignableFrom<IEnumerable<ProjectMemberResponse>>(dto.Value).ToList();

        Assert.True(list.Single(m => m.UserId == responsible.Id).CanEditMembers);
        Assert.True(list.Single(m => m.UserId == worker.Id).CanEditRole);
    }

    [Fact]
    public async Task ProjectResponsible_CannotRemoveOtherResponsible()
    {
        var db = CreateInMemoryDb("members_responsible_vs_responsible");
        var manager = MakeUser("m22@t.local", Roles.Manager);
        var responsible = MakeUser("r22@t.local", Roles.Employee);
        var otherResponsible = MakeUser("r22b@t.local", Roles.Employee);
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
            UserId = otherResponsible.Id,
            ProjectRole = ProjectMemberRole.Responsible
        });

        await db.Users.AddRangeAsync(manager, responsible, otherResponsible);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, responsible.Id, Roles.Employee);

        var result = await controller.RemoveMember(project.Id, otherResponsible.Id);
        Assert.IsType<ForbidResult>(result);
        Assert.NotNull(await db.ProjectMembers
            .FirstOrDefaultAsync(m => m.ProjectId == project.Id && m.UserId == otherResponsible.Id));
    }

    [Fact]
    public async Task Admin_CanChangeProjectManagerRole()
    {
        var db = CreateInMemoryDb("admin_manager_role");
        var admin = MakeUser("a16@t.local", Roles.Admin);
        var manager = MakeUser("m17@t.local", Roles.Manager);
        var project = MakeProject(manager.Id);

        project.Members.Add(new ProjectMember
        {
            ProjectId = project.Id,
            UserId = manager.Id,
            ProjectRole = ProjectMemberRole.Member
        });

        await db.Users.AddRangeAsync(admin, manager);
        await db.Projects.AddAsync(project);
        await db.SaveChangesAsync();

        var controller = new ProjectsController(db, NullLogger<ProjectsController>.Instance);
        Auth(controller, admin.Id, Roles.Admin);

        var result = await controller.UpdateMemberRole(
            project.Id,
            manager.Id,
            new AddProjectMemberRequest { UserId = manager.Id, ProjectRole = ProjectMemberRole.Responsible });

        Assert.IsType<NoContentResult>(result);
    }

    // ============================================================
    // Создание задачи с составом: проект выбирается в форме
    // ============================================================

    [Fact]
    public async Task CreateTask_WithProjectAndMembers_IsCreatedInOneRequest()
    {
        var db = CreateInMemoryDb("tasks_create_with_project");
        var manager = MakeUser("m18@t.local", Roles.Manager);
        var worker = MakeUser("w18@t.local", Roles.Employee);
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
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Задача с проектом и участниками",
            AssigneeId = worker.Id,
            MemberIds = new List<Guid> { worker.Id, manager.Id },
            DurationDays = 10
        });

        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        var dto = Assert.IsType<ProjectTaskResponse>(created.Value);

        Assert.Equal(project.Id, dto.ProjectId);
        Assert.Equal(2, dto.Members.Count);
        Assert.Contains(dto.Members, m => m.UserId == worker.Id && m.IsResponsible);
        Assert.Contains(dto.Members, m => m.UserId == manager.Id && !m.IsResponsible);
    }

    [Fact]
    public async Task CreateTask_WithSelfAsMember_IsAllowed()
    {
        var db = CreateInMemoryDb("tasks_self_member");
        var manager = MakeUser("m19@t.local", Roles.Manager);
        var worker = MakeUser("w19@t.local", Roles.Employee);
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
        Auth(controller, manager.Id, Roles.Manager);

        var result = await controller.Create(new CreateTaskRequest
        {
            ProjectId = project.Id,
            Title = "Задача, где руководитель — исполнитель",
            AssigneeId = manager.Id,
            MemberIds = new List<Guid> { manager.Id },
            DurationDays = 3
        });

        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        var dto = Assert.IsType<ProjectTaskResponse>(created.Value);

        Assert.Single(dto.Members);
        Assert.True(dto.Members[0].IsResponsible);
        Assert.True(dto.CanTrack);
    }
}
