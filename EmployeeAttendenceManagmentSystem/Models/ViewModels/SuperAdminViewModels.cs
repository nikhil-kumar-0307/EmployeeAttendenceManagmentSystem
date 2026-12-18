using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace EmployeeAttendenceManagmentSystem.Models.ViewModels
{
    // ---------------- Home ----------------
    public class SuperAdminHomeVm
    {
        public string DisplayName { get; set; }
        public DateTime Date { get; set; }

        public int EmployeeCount { get; set; }
        public int ManagerCount { get; set; }
        public int AssignedCount { get; set; }
        public int AdminCount { get; set; }

        // company-wide, for Date
        public int Present { get; set; }
        public int Absent { get; set; }
        public int WeeklyOff { get; set; }
        public int NotMarked { get; set; }
    }

    // ---------------- All employees, one day ----------------
    public class AllAttendanceRow : EmployeeBrief
    {
        public string Status { get; set; }
        public string InText { get; set; }
        public string OutText { get; set; }
        public string HoursText { get; set; }
        public string StatusClass { get { return (Status ?? "").ToLower().Replace(" ", ""); } }
    }

    public class AllAttendanceVm
    {
        public static readonly int[] PageSizes = new[] { 10, 25, 50, 100 };
        public int PageSize { get; set; } = 25;

        public DateTime Date { get; set; }
        public string Query { get; set; }
        public string Department { get; set; }
        public string StatusFilter { get; set; }
        public List<string> Departments { get; set; } = new List<string>();

        public List<AllAttendanceRow> Rows { get; set; } = new List<AllAttendanceRow>();

        // counts are for everyone matching the search / department (before the status filter)
        public int Present { get; set; }
        public int Absent { get; set; }
        public int WeeklyOff { get; set; }
        public int NotMarked { get; set; }
        public int Everyone { get { return Present + Absent + WeeklyOff + NotMarked; } }

        public int Page { get; set; } = 1;
        public int TotalCount { get; set; }   // rows after the status filter
        public int TotalPages { get { return Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize)); } }
        public int FirstItem { get { return TotalCount == 0 ? 0 : (Page - 1) * PageSize + 1; } }
        public int LastItem { get { return Math.Min(Page * PageSize, TotalCount); } }
    }

    // ---------------- Admin accounts ----------------
    public class AdminAccountRow
    {
        public int Id { get; set; }
        public string EmployeeCode { get; set; }
        public string FullName { get; set; }
        public string Email { get; set; }
        public string Department { get; set; }
        public string Role { get; set; }
        public bool IsActive { get; set; }
        public DateTime? LastLoginAt { get; set; }
        public bool IsMe { get; set; }
    }

    public class AdminsVm
    {
        public List<AdminAccountRow> Admins { get; set; } = new List<AdminAccountRow>();
    }

    public class AddAdminDto
    {
        [Required(ErrorMessage = "Enter the admin ID.")]
        [StringLength(20, ErrorMessage = "The admin ID can be at most 20 characters.")]
        public string EmployeeCode { get; set; }

        [Required(ErrorMessage = "Enter the full name.")]
        [StringLength(100)]
        public string FullName { get; set; }

        [StringLength(100)]
        public string Email { get; set; }

        [StringLength(100)]
        public string Department { get; set; }

        // "Admin" or "Viewer" (a SuperAdmin cannot be created here)
        public string Role { get; set; }

        [Required(ErrorMessage = "Enter a password.")]
        [StringLength(50, MinimumLength = 6, ErrorMessage = "The password must be 6 to 50 characters.")]
        public string Password { get; set; }
    }
}