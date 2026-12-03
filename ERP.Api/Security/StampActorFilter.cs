using System.Collections;
using System.Security.Claims;
using ERP.Shared.DTOs;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ERP.Api.Security;

/// <summary>
/// Write DTOs carry CreatedBy/UpdatedBy, and many services copy them onto the record. Those
/// values come from the browser, so anyone could put someone else's name on a change.
/// Before every action, overwrite them with the signed-in user from the token.
/// </summary>
public sealed class StampActorFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true) return;
        var raw = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        if (!Guid.TryParse(raw, out var id) || id == Guid.Empty) return;
        var actor = id.ToString();
        foreach (var arg in context.ActionArguments.Values) Stamp(arg, actor);
    }

    private static void Stamp(object? arg, string actor)
    {
        switch (arg)
        {
            case CreateDto c: c.CreatedBy = actor; break;
            case UpdateDto u: u.UpdatedBy = actor; break;
            case IEnumerable list and not string:
                foreach (var item in list) if (item is CreateDto or UpdateDto) Stamp(item, actor);
                break;
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
