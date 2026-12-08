using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MIniProject.Services;

namespace MIniProject.Controllers;

[Authorize]
[Route("Search")]
public class SearchController : Controller
{
    private readonly GlobalSearchService _search;

    public SearchController(GlobalSearchService search)
    {
        _search = search;
    }

    /// <summary>
    /// Role-scoped JSON lookup for the shared page search bar.
    /// Always returns 200 with an error message for invalid / empty-match queries (never a crash page).
    /// </summary>
    [HttpGet("Query")]
    [Produces("application/json")]
    public async Task<IActionResult> Query([FromQuery] string? q, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _search.SearchAsync(User, q, cancellationToken);
            return Json(response);
        }
        catch
        {
            return Json(new GlobalSearchResponse
            {
                Ok = false,
                Error = "Search is temporarily unavailable. Try again.",
                Query = (q ?? string.Empty).Trim()
            });
        }
    }
}
