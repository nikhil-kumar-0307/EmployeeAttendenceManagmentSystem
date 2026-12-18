using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Web.Mvc;
using System.Web.Security;
using EmployeeAttendenceManagmentSystem.Models;
using EmployeeAttendenceManagmentSystem.Models.Punches;
using EmployeeAttendenceManagmentSystem.Models.Qms;
using EmployeeAttendenceManagmentSystem.Models.ViewModels;

namespace EmployeeAttendenceManagmentSystem.Controllers
{
    public class SuperAdminDashboardController : Controller
    {
        private readonly AttendanceDbContext _db = new AttendanceDbContext();   // users, reporting lines
        private readonly QmsDbContext _qms = new QmsDbContext();                // employee master (read-only)
        private readonly PunchDbContext _log = new PunchDbContext();            // punches (read-only)

        private string Me { get { return Session["EmployeeCode"] as string; } }

        // Only a signed-in SuperAdmin may use anything in this controller
        protected override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            if (Me == null || (Session["Role"] as string) != UserRoles.SuperAdmin)
            {
                FormsAuthentication.SignOut();
                filterContext.Result = RedirectToAction("Login", "Account");
                return;
            }
            base.OnActionExecuting(filterContext);
        }

        // =====================================================================
        //  HOME
        // =====================================================================

        // GET: /SuperAdminDashboard
        public ActionResult Index()
        {
            var today = DateTime.Today;
            var d = BuildDay(today, null, null, null, 1, true);

            var vm = new SuperAdminHomeVm
            {
                DisplayName = FirstName(Session["FullName"] as string),
                Date = today,
                EmployeeCount = _qms.EmployeeMasters.Count(),
                ManagerCount = _db.ReportingLines.Select(r => r.ManagerEmployeeNo).Distinct().Count(),
                AssignedCount = _db.ReportingLines.Select(r => r.EmployeeNo).Distinct().Count(),
                AdminCount = _db.Users.Count(u => u.Role == UserRoles.Admin && u.IsActive),
                Present = d.Present,
                Absent = d.Absent,
                WeeklyOff = d.WeeklyOff,
                NotMarked = d.NotMarked
            };
            return View(vm);
        }

        // =====================================================================
        //  ATTENDANCE OF ALL EMPLOYEES
        // =====================================================================

        // GET: /SuperAdminDashboard/Attendance?date=2026-12-18&q=...&dept=...&status=Absent&page=1
        public ActionResult Attendance(string date, string q, string dept, string status, int? page)
        {
            ViewBag.Crumb = "All attendance";
            var vm = BuildDay(ParseDate(date), q, dept, status, page ?? 1, false);
            return View(vm);
        }

        // GET: /SuperAdminDashboard/EmployeeMonthly?employeeNo=9001&month=2026-12
        // Month "2026-12" means the cycle 16 Nov 2026 to 15 Dec 2026
        public ActionResult EmployeeMonthly(string employeeNo, string month)
        {
            employeeNo = (employeeNo ?? "").Trim();
            if (employeeNo.Length == 0)
                return RedirectToAction("Attendance");

            bool known = _qms.EmployeeMasters.Any(e => e.EmployeeNo == employeeNo)
                      || _log.Punches.Any(p => p.EmpCode == employeeNo);
            if (!known)
                return HttpNotFound();

            ViewBag.Crumb = "All attendance";
            return View(BuildMonth(employeeNo, ParseMonth(month)));
        }

        // =====================================================================
        //  ADMIN ACCOUNTS
        // =====================================================================

        // GET: /SuperAdminDashboard/Admins
        public ActionResult Admins()
        {
            ViewBag.Crumb = "Admin accounts";
            var me = Me;
            var vm = new AdminsVm
            {
                Admins = _db.Users
                    .Where(u => u.Role == UserRoles.Admin || u.Role == UserRoles.SuperAdmin)
                    .OrderBy(u => u.Role).ThenBy(u => u.FullName)
                    .ToList()
                    .Select(u => new AdminAccountRow
                    {
                        Id = u.Id,
                        EmployeeCode = u.EmployeeCode,
                        FullName = u.FullName,
                        Email = u.Email,
                        Department = u.Department,
                        Role = u.Role,
                        IsActive = u.IsActive,
                        LastLoginAt = u.LastLoginAt,
                        IsMe = string.Equals(u.EmployeeCode, me, StringComparison.OrdinalIgnoreCase)
                    }).ToList()
            };
            return View(vm);
        }

        // POST: /SuperAdminDashboard/AddAdmin
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult AddAdmin(AddAdminDto model)
        {
            if (!ModelState.IsValid)
            {
                TempData["Error"] = ModelState.Values.SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage).FirstOrDefault() ?? "Check the details and try again.";
                return RedirectToAction("Admins");
            }

            var code = model.EmployeeCode.Trim();
            if (_db.Users.Any(u => u.EmployeeCode == code))
            {
                TempData["Error"] = "An account with the ID " + code + " already exists.";
                return RedirectToAction("Admins");
            }

            _db.Users.Add(new User
            {
                EmployeeCode = code,
                FullName = model.FullName.Trim(),
                Email = (model.Email ?? "").Trim(),
                Department = (model.Department ?? "").Trim(),
                Password = model.Password.Trim(),
                Role = UserRoles.Admin,
                IsActive = true
            });
            _db.SaveChanges();

            TempData["Success"] = model.FullName.Trim() + " was added as an admin.";
            return RedirectToAction("Admins");
        }

        // POST: /SuperAdminDashboard/ToggleAdmin
        // Switches an admin account on or off. A SuperAdmin account (or your own) cannot be switched off here.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ToggleAdmin(int id)
        {
            var user = _db.Users.FirstOrDefault(u => u.Id == id);
            if (user == null)
            {
                TempData["Error"] = "Account not found.";
                return RedirectToAction("Admins");
            }

            if (user.Role == UserRoles.SuperAdmin ||
                string.Equals(user.EmployeeCode, Me, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "This account cannot be switched off here.";
                return RedirectToAction("Admins");
            }

            user.IsActive = !user.IsActive;
            _db.SaveChanges();

            TempData["Success"] = user.FullName + (user.IsActive ? " was activated." : " was deactivated.");
            return RedirectToAction("Admins");
        }

        // POST: /SuperAdminDashboard/ResetAdminPassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ResetAdminPassword(int id, string newPassword)
        {
            newPassword = (newPassword ?? "").Trim();
            if (newPassword.Length < 6 || newPassword.Length > 50)
            {
                TempData["Error"] = "The new password must be 6 to 50 characters.";
                return RedirectToAction("Admins");
            }

            var user = _db.Users.FirstOrDefault(u => u.Id == id && u.Role == UserRoles.Admin);
            if (user == null)
            {
                TempData["Error"] = "Admin account not found.";
                return RedirectToAction("Admins");
            }

            user.Password = newPassword;
            _db.SaveChanges();

            // lift any sign-in lock for this admin
            System.Web.HttpRuntime.Cache.Remove("loginfail:Admin:" + user.EmployeeCode.ToLowerInvariant());

            TempData["Success"] = "Password of " + user.FullName + " was changed.";
            return RedirectToAction("Admins");
        }

        // =====================================================================
        //  attendance logic
        // =====================================================================

        // Present    = at least one punch that day
        // Weekly off = no punch on a Sunday
        // Not marked = no punch yet today / in the future
        // Absent     = no punch on a past working day
        private static string StatusFor(DateTime date, bool hasPunch)
        {
            if (hasPunch) return AttendanceStatus.Present;
            if (date.DayOfWeek == DayOfWeek.Sunday) return AttendanceStatus.WeeklyOff;
            if (date.Date >= DateTime.Today) return AttendanceStatus.NotMarked;
            return AttendanceStatus.Absent;
        }

        // Everyone in the QMS employee master (filtered), with their status for one day.
        // Punches live in another database, so the two are matched in memory:
        //   1. employees matching the search / department  (QMS)
        //   2. the set of employee codes that punched that day  (punch log)
        //   3. status filter + paging, then punch times only for the 50 rows shown
        private AllAttendanceVm BuildDay(DateTime day, string q, string dept, string statusFilter, int page, bool countsOnly)
        {
            q = (q ?? "").Trim();
            dept = (dept ?? "").Trim();
            statusFilter = (statusFilter ?? "").Trim();
            var next = day.AddDays(1);

            var vm = new AllAttendanceVm
            {
                Date = day,
                Query = q,
                Department = dept,
                StatusFilter = statusFilter
            };

            if (!countsOnly)
            {
                vm.Departments = _qms.EmployeeMasters
                    .Where(e => e.Department != null && e.Department != "")
                    .Select(e => e.Department).Distinct().OrderBy(d => d).ToList();
            }

            IQueryable<QmsEmployee> emps = _qms.EmployeeMasters;
            if (q.Length > 0)
                emps = emps.Where(e => e.EmployeeNo.Contains(q) || e.EmployeeName.Contains(q));
            if (dept.Length > 0)
                emps = emps.Where(e => e.Department == dept);

            var people = emps.OrderBy(e => e.EmployeeName)
                .Select(e => new { e.EmployeeNo, e.EmployeeName, e.Department, e.Designation })
                .ToList();

            var punched = new HashSet<string>(
                _log.Punches
                    .Where(p => p.TransactionDateTime >= day && p.TransactionDateTime < next)
                    .Select(p => p.EmpCode).Distinct().ToList(),
                StringComparer.OrdinalIgnoreCase);

            var all = people
                .Select(p => new { Person = p, Status = StatusFor(day, punched.Contains(p.EmployeeNo)) })
                .ToList();

            vm.Present = all.Count(x => x.Status == AttendanceStatus.Present);
            vm.Absent = all.Count(x => x.Status == AttendanceStatus.Absent);
            vm.WeeklyOff = all.Count(x => x.Status == AttendanceStatus.WeeklyOff);
            vm.NotMarked = all.Count(x => x.Status == AttendanceStatus.NotMarked);

            var filtered = statusFilter.Length > 0
                ? all.Where(x => x.Status == statusFilter).ToList()
                : all;
            vm.TotalCount = filtered.Count;
            if (countsOnly) return vm;

            vm.Page = Math.Min(Math.Max(1, page), vm.TotalPages);
            var pageItems = filtered.Skip((vm.Page - 1) * AllAttendanceVm.PageSize)
                                    .Take(AllAttendanceVm.PageSize).ToList();

            var summaries = Summaries(pageItems.Select(x => x.Person.EmployeeNo).ToList(), day, next)
                .GroupBy(s => s.EmpCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var x in pageItems)
            {
                PunchSummary s;
                summaries.TryGetValue(x.Person.EmployeeNo, out s);

                vm.Rows.Add(new AllAttendanceRow
                {
                    EmployeeNo = x.Person.EmployeeNo,
                    Name = TitleCase(x.Person.EmployeeName),
                    Department = x.Person.Department,
                    Designation = x.Person.Designation,
                    Status = x.Status,
                    InText = s != null ? TimeText(s.First) : "-",
                    OutText = s != null && s.Count > 1 ? TimeText(s.Last) : "-",
                    HoursText = s != null ? HoursText(s) : "-"
                });
            }
            return vm;
        }

        // First punch = In, last punch = Out (when there is more than one punch)
        private List<PunchSummary> Summaries(List<string> codes, DateTime start, DateTime end)
        {
            if (codes.Count == 0) return new List<PunchSummary>();

            return _log.Punches
                .Where(p => codes.Contains(p.EmpCode)
                            && p.TransactionDateTime >= start
                            && p.TransactionDateTime < end)
                .GroupBy(p => new { p.EmpCode, Day = DbFunctions.TruncateTime(p.TransactionDateTime) })
                .Select(g => new PunchSummary
                {
                    EmpCode = g.Key.EmpCode,
                    Day = g.Key.Day,
                    First = g.Min(x => x.TransactionDateTime),
                    Last = g.Max(x => x.TransactionDateTime),
                    Count = g.Count(),
                    Name = g.Max(x => x.EmplName)
                })
                .ToList();
        }

        private string NameFromLog(string code)
        {
            return _log.Punches.Where(p => p.EmpCode == code).Select(p => p.EmplName).FirstOrDefault();
        }

        // Cycle for month M = 16th of month M-1 to 15th of month M
        private MonthlyAttendanceVm BuildMonth(string employeeNo, DateTime month)
        {
            var emp = _qms.EmployeeMasters.FirstOrDefault(e => e.EmployeeNo == employeeNo);

            var start = new DateTime(month.Year, month.Month, 1).AddMonths(-1).AddDays(15);   // 16th of previous month
            var end = month.AddDays(15);                                                       // 16th of selected month (exclusive)

            var perDay = Summaries(new List<string> { employeeNo }, start, end)
                .Where(s => s.Day.HasValue)
                .GroupBy(s => s.Day.Value.Date)
                .ToDictionary(g => g.Key, g => g.First());

            string name = emp != null ? emp.EmployeeName : null;
            if (string.IsNullOrWhiteSpace(name))
                name = NameFromLog(employeeNo) ?? employeeNo;

            var vm = new MonthlyAttendanceVm
            {
                EmployeeNo = employeeNo,
                EmployeeName = TitleCase(name),
                Department = emp != null ? emp.Department : "",
                Designation = emp != null ? emp.Designation : "",
                Month = month,
                IsSelf = false
            };

            int days = (end - start).Days;
            for (int i = 0; i < days; i++)
            {
                var date = start.AddDays(i);
                PunchSummary s;
                perDay.TryGetValue(date, out s);

                var row = new DayRow
                {
                    Date = date,
                    Status = StatusFor(date, s != null),
                    InText = s != null ? TimeText(s.First) : "-",
                    OutText = s != null && s.Count > 1 ? TimeText(s.Last) : "-",
                    HoursText = s != null ? HoursText(s) : "-",
                    Punches = s != null ? s.Count : 0
                };
                vm.Rows.Add(row);

                switch (row.Status)
                {
                    case AttendanceStatus.Present: vm.Present++; break;
                    case AttendanceStatus.Absent: vm.Absent++; break;
                    case AttendanceStatus.WeeklyOff: vm.WeeklyOff++; break;
                    default: vm.NotMarked++; break;
                }
            }
            return vm;
        }

        // ---------------- small helpers ----------------

        private static string TimeText(DateTime time)
        {
            return time.ToString("hh:mm tt", CultureInfo.InvariantCulture);
        }

        private static string HoursText(PunchSummary s)
        {
            if (s.Count < 2 || s.Last <= s.First) return "-";
            var span = s.Last - s.First;
            return string.Format("{0}h {1:00}m", (int)span.TotalHours, span.Minutes);
        }

        private static DateTime ParseMonth(string month)
        {
            DateTime d;
            if (!string.IsNullOrEmpty(month) &&
                DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                return new DateTime(d.Year, d.Month, 1);

            // No month chosen: show the cycle that contains today (from the 16th we are in next month's cycle)
            var now = DateTime.Today;
            var first = new DateTime(now.Year, now.Month, 1);
            return now.Day >= 16 ? first.AddMonths(1) : first;
        }

        private static DateTime ParseDate(string date)
        {
            DateTime d;
            if (!string.IsNullOrEmpty(date) &&
                DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                return d.Date;
            return DateTime.Today;
        }

        private static string TitleCase(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.Trim().ToLower());
        }

        private static string FirstName(string fullName)
        {
            var name = TitleCase(fullName);
            return name.Split(' ').FirstOrDefault() ?? name;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _db.Dispose(); _qms.Dispose(); _log.Dispose(); }
            base.Dispose(disposing);
        }
    }
}