using AIEngineConnectivity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIEngineNexus.Controllers
{
    [ApiController]
    [Route("internal/service-auth")]
    public class ServiceAuthenticationController : ControllerBase
    {
        [HttpGet("ping")]
        [Authorize(
            AuthenticationSchemes = ServiceAuthenticationDefaults.GatewayScheme,
            Policy = "GatewayAuthPing")]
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
