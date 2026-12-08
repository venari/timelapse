using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace timelapse.api{

    // Settings the React app needs at start-up. They come from the API's configuration rather
    // than being baked into the bundle, because the bundle is built once and committed, and
    // each deployment points at its own Grafana environment.
    [Route("api/[controller]")]
    [ApiController]
    [AllowAnonymous]
    public class ClientConfigController : ControllerBase{

        public ClientConfigController(IConfiguration config, IHostEnvironment env){
            _config = config;
            _env = env;
        }

        private readonly IConfiguration _config;
        private readonly IHostEnvironment _env;

        // faroUrl: Grafana Faro collector URL (Grafana Cloud > Frontend Observability); empty
        // turns front-end telemetry off. environment matches the API's Loki label.
        [HttpGet]
        public ActionResult<object> Get(){
            var environment = _config["Grafana:Environment"] is { Length: > 0 } name ? name : _env.EnvironmentName;
            return new {
                faroUrl = _config["Grafana:Faro:Url"] ?? "",
                environment,
            };
        }
    }
}
