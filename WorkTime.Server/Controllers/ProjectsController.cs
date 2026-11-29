using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WorkTime.Server.Data;
using WorkTime.Server.DTOs;
using WorkTime.Server.Models;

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
    /// Admin видит все проекты; остальные — проекты, где они явно добавлены
    /// в участники, плюс проекты, где они являются менеджером. Проект без
    /// явно заданных участников остаётся общим (доступен всем).
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<IEnumerable<ProjectResponse>>> GetAll()
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        IQueryable<Project> query = _dbContext.Projects
            .AsNoTracking()
            .Include(p => p.Members)
            .AsQueryable();

        if (currentRole != "Admin")
        {
            query = query.Where(p =>
                p.ManagerId == currentUserId ||
                p.Members.Count == 0 ||
                p.Members.Any(m => m.UserId == currentUserId));
        }

        var projects = await query
            .OrderBy(p => p.Name)
            .ToListAsync();

        return Ok(projects.Select(ToResponse));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProjectResponse>> GetById(Guid id)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await _dbContext.Projects
            .AsNoTracking()
            .Include(p => p.Members)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (project is null)
            return NotFound();

        if (!IsProjectAccessible(project, currentUserId, currentRole))
            return Forbid();

        return Ok(ToResponse(project));
    }

    [HttpPost]
    public async Task<ActionResult<ProjectResponse>> Create([FromBody] CreateProjectRequest req)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "Project name is required" });

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = req.Name,
            Description = req.Description,
            ManagerId = currentUserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _dbContext.Projects.Add(project);
        await _dbContext.SaveChangesAsync();

        return CreatedAtAction(nameof(GetById), new { id = project.Id }, ToResponse(project));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProjectResponse>> Update(Guid id, [FromBody] UpdateProjectRequest req)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await _dbContext.Projects.FindAsync(id);
        if (project is null)
            return NotFound();

        // Only manager or admin can update
        if (currentRole != "Admin" && project.ManagerId != currentUserId)
            return Forbid();

        if (req.Name != null)
            project.Name = req.Name;
        if (req.Description != null)
            project.Description = req.Description;
        project.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        return Ok(ToResponse(project));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await _dbContext.Projects.FindAsync(id);
        if (project is null)
            return NotFound();

        if (currentRole != "Admin" && project.ManagerId != currentUserId)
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
    // УЧАСТНИКИ ПРОЕКТА (жёсткая привязка, управляет только Admin)
    // ============================================================

    [HttpGet("{id:guid}/members")]
    public async Task<ActionResult<IEnumerable<ProjectMemberResponse>>> GetMembers(Guid id)
    {
        if (!TryGetCurrentUser(out var currentUserId, out var currentRole))
            return Unauthorized();

        var project = await _dbContext.Projects
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id);

        if (project is null)
            return NotFound();

        if (currentRole != "Admin" && project.ManagerId != currentUserId)
            return Forbid();

        var members = await _dbContext.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == id)
            .Join(_dbContext.Users, m => m.UserId, u => u.Id, (m, u) => new ProjectMemberResponse
            {
                UserId = u.Id,
                Email = u.Email,
                FullName = u.FullName,
                Role = u.Role
            })
            .ToListAsync();

        return Ok(members);
    }

    [HttpPost("{id:guid}/members")]
    public async Task<IActionResult> AddMember(Guid id, [FromBody] AddProjectMemberRequest req)
    {
        if (!TryGetCurrentUser(out _, out var currentRole))
            return Unauthorized();

        if (currentRole != "Admin")
            return Forbid();

        var projectExists = await _dbContext.Projects.AnyAsync(p => p.Id == id);
        if (!projectExists)
            return NotFound();

        var userExists = await _dbContext.Users.AnyAsync(u => u.Id == req.UserId);
        if (!userExists)
            return BadRequest(new { message = "User does not exist." });

        var already = await _dbContext.ProjectMembers
            .AnyAsync(m => m.ProjectId == id && m.UserId == req.UserId);
        if (already)
            return Conflict(new { message = "Пользователь уже добавлен в проект." });

        _dbContext.ProjectMembers.Add(new ProjectMember
        {
            ProjectId = id,
            UserId = req.UserId
        });

        await _dbContext.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    public async Task<IActionResult> RemoveMember(Guid id, Guid userId)
    {
        if (!TryGetCurrentUser(out _, out var currentRole))
            return Unauthorized();

        if (currentRole != "Admin")
            return Forbid();

        var member = await _dbContext.ProjectMembers
            .FirstOrDefaultAsync(m => m.ProjectId == id && m.UserId == userId);

        if (member is null)
            return NotFound();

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
        role = "Employee";

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdClaim, out userId))
            return false;

        role = User.FindFirstValue(ClaimTypes.Role) ?? "Employee";
        return true;
    }

    /// <summary>
    /// Проверка доступа к проекту. Совпадает с фильтром в GetAll: Admin — все,
    /// менеджер — свой, остальные — участники либо общий проект без участников.
    /// </summary>
    private static bool IsProjectAccessible(Project project, Guid userId, string role)
    {
        if (role == "Admin")
            return true;

        if (project.ManagerId == userId)
            return true;

        if (project.Members.Count == 0)
            return true;

        return project.Members.Any(m => m.UserId == userId);
    }

    private static ProjectResponse ToResponse(Project project)
    {
        return new ProjectResponse
        {
            Id = project.Id,
            Name = project.Name,
            Description = project.Description,
            ManagerId = project.ManagerId,
            CreatedAt = project.CreatedAt,
            UpdatedAt = project.UpdatedAt,
            MemberCount = project.Members?.Count ?? 0
        };
    }
}
