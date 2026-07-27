using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using System.Linq;
using System.Security.Claims;

namespace BigBakeryERP.Attributes
{
    public class RequireAdminAttribute : Attribute, IPageFilter
    {
        public void OnPageHandlerExecuting(PageHandlerExecutingContext context)
        {
            var user = context.HttpContext.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var roleClaim = user.FindFirst("Role")?.Value;
                
                if (roleClaim != "Admin")
                {
                    // User is not an admin, deny access
                    context.Result = new RedirectToPageResult("/CompanyLogin");
                    return;
                }
            }
            else
            {
                // Not authenticated, redirect to login
                context.Result = new RedirectToPageResult("/CompanyLogin");
                return;
            }
        }

        public void OnPageHandlerExecuted(PageHandlerExecutedContext context)
        {
            // Do nothing after execution
        }

        public void OnPageHandlerSelected(PageHandlerSelectedContext context)
        {
            // Do nothing when handler is selected
        }
    }
}


