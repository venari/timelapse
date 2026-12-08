namespace timelapse.api.Helpers
{
    public static class PublicUrlHelper
    {
        // Absolute link for emails. PublicBaseUrl (if configured) beats the request's Host header,
        // which a caller controls.
        public static string PublicUrl(this HttpRequest request, IConfiguration configuration, string path)
        {
            var configured = configuration["PublicBaseUrl"];
            var baseUrl = string.IsNullOrWhiteSpace(configured) ? $"{request.Scheme}://{request.Host}" : configured.TrimEnd('/');
            return baseUrl + path;
        }
    }
}
