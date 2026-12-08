using System;
using System.Linq;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using timelapse.api.Areas.Identity.Data;
using timelapse.core.models;
using timelapse.infrastructure;

namespace timelapse.api.Data
{

    public static class DbInitializer
    {
        public const string RoleName_Admin = "Admin";

        public static void Initialize(AppDbContext context, UserManager<AppUser> userManager, RoleManager<IdentityRole> roleManager, Microsoft.Extensions.Configuration.IConfiguration configuration)
        {
            context.Database.EnsureCreated();

            // Create roles first
            CreateRoleIfNotExists(roleManager, RoleName_Admin);

            // Bootstrap a first Venari staff account on an empty database, only if one is configured
            // (InitialAdmin:Email / InitialAdmin:Password, e.g. user-secrets). Never a password in
            // source: this used to create admin@enviroeyes with a fixed password on every startup.
            var initialAdminEmail = configuration["InitialAdmin:Email"];
            var initialAdminPassword = configuration["InitialAdmin:Password"];
            if (!string.IsNullOrWhiteSpace(initialAdminEmail) && !string.IsNullOrWhiteSpace(initialAdminPassword))
            {
                CreateUserIfNotExists(userManager, initialAdminEmail, initialAdminEmail, initialAdminPassword, RoleName_Admin);
            }



            if (!context.EventTypes.Any())
            {
                context.EventTypes.AddRange(
                    new EventType() { Name = "Test", Description = "Test" },
                    new EventType() { Name = "Sediment Discharge", Description = "Sediment Discharge" },
                    new EventType() { Name = "Water Level", Description = "Water Level" },
                    new EventType() { Name = "Paint Discharge", Description = "Paint Discharge" },
                    new EventType() { Name = "Effluent Discharge", Description = "Effluent Discharge" },
                    new EventType() { Name = "Condensation", Description = "Condensation" },
                    new EventType() { Name = "Lighting Issue", Description = "Lighting Issue" },
                    new EventType() { Name = "Other Camera Issue", Description = "Other Camera Issue" }
                );
                context.SaveChanges();
            }



        }

        private static void CreateRoleIfNotExists(RoleManager<IdentityRole> roleManager, string roleName)
        {
            if (!roleManager.RoleExistsAsync(roleName).Result)
            {
                var role = new IdentityRole(roleName);
                roleManager.CreateAsync(role).Wait();
            }
        }

        private static void CreateUserIfNotExists(UserManager<AppUser> userManager, string userName, string email, string password, string roleName)
        {
            if (userManager.FindByNameAsync(userName).Result == null)
            {
                var user = new AppUser
                {
                    UserName = userName,
                    Email = email,
                    EmailConfirmed = true
                };

                var result = userManager.CreateAsync(user, password).Result;
                if (result.Succeeded)
                {
                    userManager.AddToRoleAsync(user, roleName).Wait();
                }
            }
        }
    }
}



