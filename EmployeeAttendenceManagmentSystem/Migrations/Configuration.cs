namespace EmployeeAttendenceManagmentSystem.Migrations
{
    using System.Data.Entity.Migrations;
    using EmployeeAttendenceManagmentSystem.Models;

    internal sealed class Configuration : DbMigrationsConfiguration<AttendanceDbContext>
    {
        public Configuration()
        {
            AutomaticMigrationsEnabled = false;
        }

        protected override void Seed(AttendanceDbContext context)
        {
            // Admin login
            context.Users.AddOrUpdate(u => u.EmployeeCode,
                new User
                {
                    EmployeeCode = "ADMIN01",
                    FullName = "System Admin",
                    Department = "IT",
                    Role = UserRoles.Admin,
                    Password = "Admin@123",
                    IsActive = true
                },
                new User
                {
                    EmployeeCode = "HR01",
                    FullName = "Attendance Viewer",
                    Password = "HR@123",   
                    Role = UserRoles.Viewer,
                    IsActive = true
                },
                new User
                {
                    EmployeeCode = "superadmin",
                    FullName = "Super Admin",
                    Role = UserRoles.SuperAdmin,
                    Password = "Super@123",
                    IsActive = true
                });
        }
    }
}