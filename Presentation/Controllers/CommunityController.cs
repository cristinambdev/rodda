using Data.Contexts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Presentation.DemoData;
using Presentation.Extensions;

namespace Presentation.Controllers;

[Authorize]
public class CommunityController(AppDbContext db) : Controller
{
    // The prototype supplies a contact list for the demo viewer, not a directory of app users.
    [HttpGet("/community")]
    public async Task<IActionResult> Community(CancellationToken cancellationToken)
    {
        ViewData["ActiveNav"] = "community";
        var userId = User.GetUserId();
        var isDemoViewer = userId == DemoDataSeeder.ViewerId
            || (userId is not null && await DemoDataSeeder.GetAdoptedViewerIds(db).AnyAsync(id => id == userId, cancellationToken));
        string[] names = isDemoViewer
            ? await db.Users
                .Where(u => u.Id.StartsWith(DemoDataSeeder.ContactPrefix))
                .OrderBy(u => u.DisplayName)
                .Select(u => u.DisplayName)
                .ToArrayAsync(cancellationToken)
            : [];
        return View(names);
    }
}
