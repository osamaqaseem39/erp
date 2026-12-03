using System.Security.Claims;
using ERP.Api.Security;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;

namespace ERP.Tests.Api;

public class StampActorFilterTests
{
    private static ActionExecutingContext Context(ClaimsPrincipal user, Dictionary<string, object?> args)
    {
        var http = new DefaultHttpContext { User = user };
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        return new ActionExecutingContext(action, new List<IFilterMetadata>(), args, controller: new object());
    }

    private static ClaimsPrincipal SignedIn(Guid id) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString())], "test"));

    [Fact]
    public void BrowserSuppliedActor_IsReplacedWithTheTokenUser()
    {
        var me = Guid.NewGuid();
        var update = new UpdateCurrencyDto { UpdatedBy = "someone-else" };
        var create = new CreateCurrencyDto { CreatedBy = "someone-else" };
        new StampActorFilter().OnActionExecuting(Context(SignedIn(me), new() { ["u"] = update, ["c"] = create }));
        Assert.Equal(me.ToString(), update.UpdatedBy);
        Assert.Equal(me.ToString(), create.CreatedBy);
    }

    [Fact]
    public void Anonymous_IsLeftAlone()
    {
        var update = new UpdateCurrencyDto { UpdatedBy = "x" };
        new StampActorFilter().OnActionExecuting(Context(new ClaimsPrincipal(new ClaimsIdentity()), new() { ["u"] = update }));
        Assert.Equal("x", update.UpdatedBy);
    }
}
