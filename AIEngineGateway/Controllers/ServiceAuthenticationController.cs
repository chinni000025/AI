using AIEngineConnectivity.Services;
using Microsoft.AspNetCore.Authorization;

namespace AIEngineGateway.Controllers
{
    [ApiController]
    [Route("internal/service-auth")]
    public class ServiceAuthenticationController : ControllerBase
    {
        [HttpGet("ping")]
        [Authorize(AuthenticationSchemes = ServiceAuthenticationDefaults.NexusScheme,
            Policy = "NexusAuthPing")]
        public IActionResult Ping()
        {
            return Ok(new
            {
                service = User.FindFirst(ServiceAuthenticationDefaults.ServiceNameClaim)?.Value,
                authenticated = User.Identity?.IsAuthenticated == true
            });
        }
    }
}
