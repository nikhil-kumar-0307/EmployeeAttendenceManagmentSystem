using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Web.Mvc;
using System.Web.Security;
using EmployeeAttendenceManagmentSystem.Helpers;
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

        // The only actions a Viewer may open: the read-only attendance pages and their own password
        private static readonly string[] ViewerActions = { "Attendance", "EmployeeMonthly", "ChangePassword" };

        private string Me { get { return Session["EmployeeCode"] as string; } }

        // SuperAdmin: every action.
        // Viewer: only ViewerActions (anything else is sent back to the attendance list).
        // Anyone else is sent to the sign-in page.
        protected override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            var role = Session["Role"] as string;
            var action = filterContext.ActionDescriptor.ActionName;

            if (Me != null && role == UserRoles.SuperAdmin)
            {
                base.OnActionExecuting(filterContext);
                return;
            }

            if (Me != null && role == UserRoles.Viewer)
            {
                bool allowed = ViewerActions.Any(a => string.Equals(a, action, StringComparison.OrdinalIgnoreCase));
                if (!allowed)
                {
                    filterContext.Result = RedirectToAction("Attendance");
                    return;
                }
                base.OnActionExecuting(filterContext);
                return;
            }

            FormsAuthentication.SignOut();
            filterContext.Result = RedirectToAction("Login", "Account");
        }

        
        // GET: /SuperAdminDashboard
        public ActionResult Index()
        {
            var today = DateTime.Today;
            var d = BuildDay(today, null, null, null, 1, 25, true);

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

        
        // GET: /SuperAdminDashboard/Attendance?date=2026-12-18&q=...&dept=...&status=Absent&page=2&size=25
        public ActionResult Attendance(string date, string q, string dept, string status, int? page, int? size)
        {
            ViewBag.Crumb = "All attendance";
            var vm = BuildDay(ParseDate(date), q, dept, status, page ?? 1, size ?? 25, false);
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

       
        // GET: /SuperAdminDashboard/Admins
        public ActionResult Admins()
        {
            ViewBag.Crumb = "Admin accounts";
            var me = Me;
            var vm = new AdminsVm
            {
                Admins = _db.Users
                    .Where(u => u.Role == UserRoles.Admin || u.Role == UserRoles.SuperAdmin || u.Role == UserRoles.Viewer)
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

            // "Admin" manages reporting lines and passwords; "Viewer" can only read attendance
            var newRole = string.Equals(model.Role, UserRoles.Viewer, StringComparison.OrdinalIgnoreCase)
                ? UserRoles.Viewer : UserRoles.Admin;

            _db.Users.Add(new User
            {
                EmployeeCode = code,
                FullName = model.FullName.Trim(),
                Email = (model.Email ?? "").Trim(),
                Department = (model.Department ?? "").Trim(),
                Password = model.Password.Trim(),
                Role = newRole,
                IsActive = true
            });
            _db.SaveChanges();

            TempData["Success"] = model.FullName.Trim() + (newRole == UserRoles.Viewer
                ? " was added as a viewer (attendance only)."
                : " was added as an admin.");
            return RedirectToAction("Admins");
        }

        // POST: /SuperAdminDashboard/ToggleAdmin
        // Switches an admin / viewer account on or off. A SuperAdmin account (or your own) cannot be switched off here.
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

            var user = _db.Users.FirstOrDefault(u => u.Id == id && u.Role != UserRoles.SuperAdmin);
            if (user == null)
            {
                TempData["Error"] = "Account not found.";
                return RedirectToAction("Admins");
            }

            user.Password = newPassword;
            _db.SaveChanges();

            // lift any sign-in lock for this account (staff sign in through the Admin toggle)
            System.Web.HttpRuntime.Cache.Remove("loginfail:Admin:" + user.EmployeeCode.ToLowerInvariant());

            TempData["Success"] = "Password of " + user.FullName + " was changed.";
            return RedirectToAction("Admins");
        }

        // GET: /SuperAdminDashboard/ChangePassword
        public ActionResult ChangePassword()
        {
            ViewBag.Crumb = "Change password";
            return View();
        }

        // POST: /SuperAdminDashboard/ChangePassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ChangePassword(string currentPassword, string newPassword, string confirmPassword)
        {
            ViewBag.Crumb = "Change password";
            currentPassword = (currentPassword ?? "").Trim();
            newPassword = (newPassword ?? "").Trim();
            confirmPassword = (confirmPassword ?? "").Trim();

            if (currentPassword.Length == 0)
            {
                TempData["Error"] = "Enter your current password.";
                return RedirectToAction("ChangePassword");
            }
            if (newPassword.Length < 6 || newPassword.Length > 50)
            {
                TempData["Error"] = "The new password must be 6 to 50 characters.";
                return RedirectToAction("ChangePassword");
            }
            if (newPassword != confirmPassword)
            {
                TempData["Error"] = "The new password and the confirmation do not match.";
                return RedirectToAction("ChangePassword");
            }
            if (newPassword == currentPassword)
            {
                TempData["Error"] = "The new password must be different from the current one.";
                return RedirectToAction("ChangePassword");
            }

            var code = Me;
            var user = _db.Users.FirstOrDefault(u => u.EmployeeCode == code &&
                (u.Role == UserRoles.SuperAdmin || u.Role == UserRoles.Viewer));
            if (user == null)
            {
                TempData["Error"] = "Account not found.";
                return RedirectToAction("ChangePassword");
            }
            if (user.Password != currentPassword)
            {
                TempData["Error"] = "The current password is not correct.";
                return RedirectToAction("ChangePassword");
            }

            user.Password = newPassword;
            _db.SaveChanges();

            TempData["Success"] = "Your password was changed.";
            return RedirectToAction("ChangePassword");
        }

        // GET: /SuperAdminDashboard/Assignments?q=...
        public ActionResult Assignments(string q)
        {
            ViewBag.Crumb = "Assign subordinates";
            var vm = new AssignmentsVm { Query = (q ?? "").Trim() };

            var groups = _db.ReportingLines
                .GroupBy(r => r.ManagerEmployeeNo)
                .Select(g => new { Manager = g.Key, Count = g.Count() })
                .ToList();
            var teamSize = groups.ToDictionary(g => g.Manager, g => g.Count, StringComparer.OrdinalIgnoreCase);

            var people = Lookup(groups.Select(g => g.Manager));
            vm.Managers = groups
                .Select(g => new ManagerRow
                {
                    EmployeeNo = g.Manager,
                    Name = people[g.Manager].Name,
                    Department = people[g.Manager].Department,
                    Designation = people[g.Manager].Designation,
                    TeamSize = g.Count
                })
                .OrderBy(m => m.Name).ToList();

            if (vm.Query.Length > 0)
            {
                foreach (var e in SearchQms(vm.Query))
                {
                    int size;
                    teamSize.TryGetValue(e.EmployeeNo, out size);
                    vm.Results.Add(new SearchRow
                    {
                        EmployeeNo = e.EmployeeNo,
                        Name = TitleCase(e.EmployeeName),
                        Department = e.Department,
                        Designation = e.Designation,
                        TeamSize = size
                    });
                }
            }
            return View(vm);
        }

        // GET: /SuperAdminDashboard/Manage?managerNo=5866&q=...
        public ActionResult Manage(string managerNo, string q)
        {
            ViewBag.Crumb = "Assign subordinates";
            managerNo = (managerNo ?? "").Trim();
            if (managerNo.Length == 0)
                return RedirectToAction("Assignments");

            var teamNumbers = _db.ReportingLines
                .Where(r => r.ManagerEmployeeNo == managerNo)
                .Select(r => r.EmployeeNo).ToList();

            if (teamNumbers.Count == 0 && !_qms.EmployeeMasters.Any(e => e.EmployeeNo == managerNo))
                return HttpNotFound();

            var people = Lookup(teamNumbers.Concat(new[] { managerNo }));

            var vm = new ManageTeamVm
            {
                Manager = people[managerNo],
                Team = teamNumbers.Select(n => people[n]).OrderBy(p => p.Name).ToList(),
                Query = (q ?? "").Trim()
            };

            if (vm.Query.Length > 0)
            {
                var found = SearchQms(vm.Query)
                    .Where(e => !string.Equals(e.EmployeeNo, managerNo, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var codes = found.Select(f => f.EmployeeNo).ToList();
                var lines = _db.ReportingLines.Where(r => codes.Contains(r.EmployeeNo)).ToList();
                var managerNames = Lookup(lines.Select(l => l.ManagerEmployeeNo));

                foreach (var e in found)
                {
                    var empLines = lines
                        .Where(l => string.Equals(l.EmployeeNo, e.EmployeeNo, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    var mine = empLines.Any(l =>
                        string.Equals(l.ManagerEmployeeNo, managerNo, StringComparison.OrdinalIgnoreCase));

                    var otherManagers = empLines
                        .Where(l => !string.Equals(l.ManagerEmployeeNo, managerNo, StringComparison.OrdinalIgnoreCase))
                        .Select(l => managerNames[l.ManagerEmployeeNo])
                        .OrderBy(m => m.Name)
                        .ToList();

                    vm.Results.Add(new SearchRow
                    {
                        EmployeeNo = e.EmployeeNo,
                        Name = TitleCase(e.EmployeeName),
                        Department = e.Department,
                        Designation = e.Designation,
                        IsInThisTeam = mine,
                        OtherManagers = otherManagers
                    });
                }
            }
            return View(vm);
        }

        // POST: /SuperAdminDashboard/AddMember
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult AddMember(string managerNo, string employeeNo, string q)
        {
            managerNo = (managerNo ?? "").Trim();
            employeeNo = (employeeNo ?? "").Trim();

            if (managerNo.Length == 0 || employeeNo.Length == 0)
                return RedirectToAction("Assignments");

            if (string.Equals(managerNo, employeeNo, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "An employee cannot report to themselves.";
                return RedirectToAction("Manage", new { managerNo, q });
            }

            if (!_qms.EmployeeMasters.Any(e => e.EmployeeNo == employeeNo))
            {
                TempData["Error"] = "Employee " + employeeNo + " was not found in the employee master.";
                return RedirectToAction("Manage", new { managerNo, q });
            }

            if (WouldCreateLoop(managerNo, employeeNo))
            {
                TempData["Error"] = "Not added: that employee is already above this manager in the reporting chain.";
                return RedirectToAction("Manage", new { managerNo, q });
            }

            bool already = _db.ReportingLines.Any(r => r.ManagerEmployeeNo == managerNo && r.EmployeeNo == employeeNo);
            if (!already)
            {
                _db.ReportingLines.Add(new ReportingLine { ManagerEmployeeNo = managerNo, EmployeeNo = employeeNo });
                _db.SaveChanges();
            }

            var names = Lookup(new[] { managerNo, employeeNo });
            if (already)
            {
                TempData["Success"] = names[employeeNo].Name + " is already in this team.";
            }
            else
            {
                int managerCount = _db.ReportingLines.Count(r => r.EmployeeNo == employeeNo);
                TempData["Success"] = names[employeeNo].Name + " added to the team of " + names[managerNo].Name + "."
                    + (managerCount > 1 ? " They now report to " + managerCount + " managers." : "");
            }
            return RedirectToAction("Manage", new { managerNo, q });
        }

        // POST: /SuperAdminDashboard/RemoveMember
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult RemoveMember(string managerNo, string employeeNo, string q)
        {
            managerNo = (managerNo ?? "").Trim();
            employeeNo = (employeeNo ?? "").Trim();

            var lines = _db.ReportingLines
                .Where(r => r.ManagerEmployeeNo == managerNo && r.EmployeeNo == employeeNo).ToList();

            if (lines.Count > 0)
            {
                _db.ReportingLines.RemoveRange(lines);
                _db.SaveChanges();
                TempData["Success"] = Lookup(new[] { employeeNo })[employeeNo].Name + " removed from the team.";
            }
            return RedirectToAction("Manage", new { managerNo, q });
        }

        // GET: /SuperAdminDashboard/ResetPasswords?q=...
        public ActionResult ResetPasswords(string q)
        {
            ViewBag.Crumb = "Reset passwords";
            var vm = new ResetPasswordsVm { Query = (q ?? "").Trim() };

            if (vm.Query.Length > 0)
            {
                vm.Results = SearchQms(vm.Query).Select(e => new ResetRow
                {
                    EmployeeNo = e.EmployeeNo,
                    Name = TitleCase(e.EmployeeName),
                    Department = e.Department,
                    Designation = e.Designation,
                    HasCustomPassword = !DobHelper.Matches(e.Password, e.DateOfBirth)
                }).ToList();
            }
            return View(vm);
        }

        // POST: /SuperAdminDashboard/ResetPassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ResetPassword(string employeeNo, string q)
        {
            employeeNo = (employeeNo ?? "").Trim();
            if (employeeNo.Length == 0)
                return RedirectToAction("ResetPasswords");

            var emp = _qms.EmployeeMasters.FirstOrDefault(e => e.EmployeeNo == employeeNo);
            if (emp == null)
            {
                TempData["Error"] = "Employee " + employeeNo + " was not found in the employee master.";
                return RedirectToAction("ResetPasswords", new { q });
            }

            var name = TitleCase(emp.EmployeeName);

            if (DobHelper.Matches(emp.Password, emp.DateOfBirth))
            {
                TempData["Success"] = name + " already uses the default password (date of birth). Any sign-in lock was cleared.";
            }
            else
            {
                var dob = emp.DateOfBirth.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                _qms.SetPassword(emp.EmployeeNo, dob);
                TempData["Success"] = name + "'s password was reset to the date of birth (" + dob + "). Any sign-in lock was cleared.";
            }

            System.Web.HttpRuntime.Cache.Remove("loginfail:Employee:" + employeeNo.ToLowerInvariant());
            System.Web.HttpRuntime.Cache.Remove("loginfail:Reset:" + employeeNo.ToLowerInvariant());

            return RedirectToAction("ResetPasswords", new { q });
        }

        // ---------------- helpers for the pages above ----------------

        private List<QmsEmployee> SearchQms(string q)
        {
            return _qms.EmployeeMasters
                .Where(e => e.EmployeeNo.Contains(q) || e.EmployeeName.Contains(q) || e.Department.Contains(q))
                .OrderBy(e => e.EmployeeName)
                .Take(25)
                .ToList();
        }

        private bool WouldCreateLoop(string managerNo, string employeeNo)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();
            queue.Enqueue(managerNo);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!seen.Add(current)) continue;

                if (string.Equals(current, employeeNo, StringComparison.OrdinalIgnoreCase))
                    return true;

                var cur = current;
                var parents = _db.ReportingLines
                    .Where(r => r.EmployeeNo == cur)
                    .Select(r => r.ManagerEmployeeNo)
                    .ToList();

                foreach (var p in parents) queue.Enqueue(p);
            }
            return false;
        }

        private Dictionary<string, EmployeeBrief> Lookup(IEnumerable<string> codes)
        {
            var list = codes.Where(c => !string.IsNullOrEmpty(c))
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var result = new Dictionary<string, EmployeeBrief>(StringComparer.OrdinalIgnoreCase);
            if (list.Count == 0) return result;

            foreach (var e in _qms.EmployeeMasters.Where(e => list.Contains(e.EmployeeNo)).ToList())
            {
                result[e.EmployeeNo] = new EmployeeBrief
                {
                    EmployeeNo = e.EmployeeNo,
                    Name = TitleCase(e.EmployeeName),
                    Department = e.Department,
                    Designation = e.Designation
                };
            }

            var missing = list.Where(c => !result.ContainsKey(c)).ToList();
            if (missing.Count > 0)
            {
                var logged = _log.Punches
                    .Where(p => missing.Contains(p.EmpCode))
                    .GroupBy(p => p.EmpCode)
                    .Select(g => new { Code = g.Key, Name = g.Max(x => x.EmplName) })
                    .ToList();

                foreach (var n in logged)
                    result[n.Code] = new EmployeeBrief { EmployeeNo = n.Code, Name = TitleCase(n.Name) };

                foreach (var c in missing.Where(c => !result.ContainsKey(c)))
                    result[c] = new EmployeeBrief { EmployeeNo = c, Name = c };
            }
            return result;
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
        //   3. status filter + paging, then punch times only for the rows shown
        private AllAttendanceVm BuildDay(DateTime day, string q, string dept, string statusFilter, int page, int pageSize, bool countsOnly)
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
                StatusFilter = statusFilter,
                PageSize = AllAttendanceVm.PageSizes.Contains(pageSize) ? pageSize : 25
            };

            if (!countsOnly)
            {
                vm.Departments = _qms.EmployeeMasters
                    .Where(e => e.Department != null && e.Department != "")
                    .Select(e => e.Department).Distinct().OrderBy(d => d).ToList();
            }

            IQueryable<QmsEmployee> emps = _qms.EmployeeMasters;
            // Every word typed must match the name, employee number, department or designation
            // ("singh fuel" finds Singh in Fuel Management).
            foreach (var word in q.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var w = word;
                emps = emps.Where(e => e.EmployeeNo.Contains(w) || e.EmployeeName.Contains(w)
                                    || e.Department.Contains(w) || e.Designation.Contains(w));
            }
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
            var pageItems = filtered.Skip((vm.Page - 1) * vm.PageSize)
                                    .Take(vm.PageSize).ToList();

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