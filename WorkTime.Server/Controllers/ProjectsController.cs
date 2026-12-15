using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkTime.Server.Data;
using WorkTime.Server.DTOs;
using WorkTime.Server.Models;
using WorkTime.Server.Services;

namespace WorkTime.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ProjectsController : ControllerBase
{
    private readonly WorkTimeDbContext _dbContext;
    private readonly ILogger<ProjectsController> _logger;

    public ProjectsController(WorkTimeDbContext dbContext, ILogger<ProjectsController> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <summary>
    /// Список проектов, доступных текущему пользователю.
    /// Admin/Director видят все проекты; остальные — проекты, где они участники
    /// или руководитель. Проект без участников остаётся общим.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<IEnumerable<ProjectResponse>>> GetAll()
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        IQueryable<Project> query = _dbContext.Projects
            .AsNoTracking()
            .Include(p => p.Members)
            .Include(p => p.Manager)
            .Include(p => p.Tasks)
            .AsQueryable();

        if (!Roles.IsAdmin(currentRole))
        {
            query = query.Where(p =>
                p.ManagerId == currentUserId ||
                p.Members.Count == 0 ||
                p.Members.Any(m => m.UserId == currentUserId));
        }

        var projects = await query
            .OrderBy(p => p.Name)
            .ToListAsync();

        return Ok(projects.Select(p => ToResponse(p, currentUserId, currentRole)));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProjectResponse>> GetById(Guid id)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await LoadProjectAsync(id);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.CanViewProject(project, currentUserId, currentRole))
            return Forbid();

        return Ok(ToResponse(project, currentUserId, currentRole));
    }

    /// <summary>
    /// Создание проекта. Доступно Admin и Director; Manager и ниже — запрещено.
    /// Создатель становится руководителем проекта.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<ProjectResponse>> Create([FromBody] CreateProjectRequest req)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        if (!Roles.IsAdmin(currentRole))
            return Forbid();

        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "Project name is required" });

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = req.Name.Trim(),
            Description = req.Description,
            ManagerId = currentUserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _dbContext.Projects.Add(project);
        await _dbContext.SaveChangesAsync();

        project.Manager = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == currentUserId);

        return CreatedAtAction(nameof(GetById), new { id = project.Id }, ToResponse(project, currentUserId, currentRole));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProjectResponse>> Update(Guid id, [FromBody] UpdateProjectRequest req)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await _dbContext.Projects
            .Include(p => p.Members)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (project is null)
            return NotFound();

        if (!ProjectAccess.IsProjectManager(project, currentUserId, currentRole))
            return Forbid();

        if (req.Name != null)
            project.Name = req.Name;

        if (req.Description != null)
            project.Description = req.Description;

        project.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        var loaded = await LoadProjectAsync(id);
        return Ok(ToResponse(loaded!, currentUserId, currentRole));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await _dbContext.Projects.FindAsync(id);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.IsProjectManager(project, currentUserId, currentRole))
            return Forbid();

        // WorkEvents.ProjectId -> Projects — FK без каскада, поэтому удаление
        // проекта с записями упало бы 500 на уровне PostgreSQL. Возвращаем 400
        // с понятным текстом, чтобы UI предложил сначала отвязать или удалить записи.
        var hasWorkEvents = await _dbContext.WorkEvents.AnyAsync(w => w.ProjectId == id);
        if (hasWorkEvents)
            return BadRequest(new
            {
                message = "К проекту привязаны рабочие записи. Сначала перенесите их на другой проект."
            });

        _dbContext.Projects.Remove(project);

        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Failed to delete project {ProjectId}", id);
            return BadRequest(new { message = "Не удалось удалить проект: есть связанные записи." });
        }

        return NoContent();
    }

    // ============================================================
    // УЧАСТНИКИ ПРОЕКТА
    // Составом проекта управляет только ответственный в этом проекте
    // (Admin/Director — любые проекты).
    // ============================================================

    [HttpGet("{id:guid}/members")]
    public async Task<ActionResult<IEnumerable<ProjectMemberResponse>>> GetMembers(Guid id)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await LoadProjectAsync(id);
        if (project is null)
            return NotFound();

        if (!ProjectAccess.CanViewProject(project, currentUserId, currentRole))
            return Forbid();

        // Фронтенд использует canEditRole/canEditMembers, чтобы скрыть управление
        // ролями и составом у того, кому это не разрешено. Составом проекта
        // управляет только ответственный в этом проекте (Admin/Director — везде).
        var isProjectAdmin = Roles.IsAdmin(currentRole);
        var isResponsible = IsProjectResponsible(project, currentUserId, currentRole);
        var canEditMembers = isProjectAdmin || isResponsible;

        var members = await _dbContext.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == id)
            .Join(_dbContext.Users, m => m.UserId, u => u.Id, (m, u) => new ProjectMemberResponse
            {
                UserId = u.Id,
                Email = u.Email,
                FullName = u.FullName,
                Role = u.Role,
                ProjectRole = m.ProjectRole
            })
            .ToListAsync();

        return Ok(members.Select(m =>
        {
            m.CanEditMembers = canEditMembers;
            m.CanEditRole = isProjectAdmin || (canEditMembers && m.UserId != currentUserId);
            return m;
        }));
    }

    [HttpPost("{id:guid}/members")]
    public async Task<IActionResult> AddMember(Guid id, [FromBody] AddProjectMemberRequest req)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await LoadProjectAsync(id);
        if (!CanAssignMembers(project, currentUserId, currentRole, req.UserId))
            return Forbid();

        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == req.UserId);
        if (user is null)
            return BadRequest(new { message = "User does not exist." });

        var existing = await _dbContext.ProjectMembers
            .FirstOrDefaultAsync(m => m.ProjectId == id && m.UserId == req.UserId);

        if (existing is not null)
        {
            existing.ProjectRole = req.ProjectRole;
            await _dbContext.SaveChangesAsync();
            return NoContent();
        }

        _dbContext.ProjectMembers.Add(new ProjectMember
        {
            ProjectId = id,
            UserId = req.UserId,
            ProjectRole = req.ProjectRole
        });

        await _dbContext.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Изменение проектной роли участника (Responsible/Member).</summary>
    [HttpPut("{id:guid}/members/{userId:guid}")]
    public async Task<IActionResult> UpdateMemberRole(
        Guid id, Guid userId, [FromBody] AddProjectMemberRequest req)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await LoadProjectAsync(id);
        if (!CanAssignMembers(project, currentUserId, currentRole, userId))
            return Forbid();

        var member = await _dbContext.ProjectMembers
            .FirstOrDefaultAsync(m => m.ProjectId == id && m.UserId == userId);

        if (member is null)
            return NotFound();

        member.ProjectRole = req.ProjectRole;
        await _dbContext.SaveChangesAsync();

        return NoContent();
    }

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    public async Task<IActionResult> RemoveMember(Guid id, Guid userId)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await LoadProjectAsync(id);
        if (project is null)
            return NotFound();

        // Собственную проектную роль (и присутствие в проекте) меняет только Admin/Director.
        if (!Roles.IsAdmin(currentRole) && userId == currentUserId)
            return Forbid();

        var member = await _dbContext.ProjectMembers
            .FirstOrDefaultAsync(m => m.ProjectId == id && m.UserId == userId);

        if (member is null)
            return NotFound();

        // Ответственный удаляет только исполнителей; других ответственных
        // и руководителей снимает Admin/Director.
        var canRemove = Roles.IsAdmin(currentRole) ||
                        (IsProjectResponsible(project, currentUserId, currentRole) &&
                         member.ProjectRole == ProjectMemberRole.Member);

        if (!canRemove)
            return Forbid();

        _dbContext.ProjectMembers.Remove(member);
        await _dbContext.SaveChangesAsync();
        return NoContent();
    }

    // ============================================================
    // HELPERS
    // ============================================================

    private bool TryGetCurrentUser(out Guid userId, out string role)
    {
        userId = Guid.Empty;
        role = Roles.Employee;

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdClaim, out userId))
            return false;

        role = User.FindFirstValue(ClaimTypes.Role) ?? Roles.Employee;
        return true;
    }

    private async Task<Project?> LoadProjectAsync(Guid projectId)
    {
        return await _dbContext.Projects
            .AsNoTracking()
            .Include(p => p.Members)
            .Include(p => p.Manager)
            .Include(p => p.Tasks)
            .FirstOrDefaultAsync(p => p.Id == projectId);
    }

    /// <summary>
    /// Может ли пользователь управлять составом проекта и ролями участников.
    /// Только ответственный в этом проекте; Admin/Director — в любом проекте.
    /// Собственную роль и своё присутствие в проекте не-админ менять не может.
    /// </summary>
    private static bool CanAssignMembers(
        Project? project, Guid userId, string role, Guid? targetUserId = null)
    {
        if (project is null)
            return false;

        if (Roles.IsAdmin(role))
            return true;

        // Собственную роль и своё присутствие в проекте меняет только Admin/Director.
        if (targetUserId.HasValue && targetUserId.Value == userId)
            return false;

        return IsProjectResponsible(project, userId, role);
    }

    /// <summary>
    /// Ответственный именно в этом проекте: права ограничены проектом,
    /// где у пользователя роль Responsible.
    /// </summary>
    private static bool IsProjectResponsible(Project project, Guid userId, string role) =>
        project.Members.Any(m =>
            m.UserId == userId && m.ProjectRole == ProjectMemberRole.Responsible);

    private static ProjectResponse ToResponse(Project project, Guid currentUserId, string currentRole)
    {
        return new ProjectResponse
        {
            Id = project.Id,
            Name = project.Name,
            Description = project.Description,
            ManagerId = project.ManagerId,
            ManagerName = project.Manager?.FullName ?? project.Manager?.Email,
            CreatedAt = project.CreatedAt,
            UpdatedAt = project.UpdatedAt,
            MemberCount = project.Members?.Count ?? 0,
            TaskCount = project.Tasks?.Count ?? 0,
            MyRole = ProjectAccess.GetProjectRole(project, currentUserId, currentRole),
            CanManageTasks = ProjectAccess.CanManageTasks(project, currentUserId, currentRole)
        };
    }
}
