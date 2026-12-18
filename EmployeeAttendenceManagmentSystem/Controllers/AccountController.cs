using System;
using System.Linq;
using System.Web;
using System.Web.Mvc;
using System.Web.Security;
using EmployeeAttendenceManagmentSystem.Helpers;
using EmployeeAttendenceManagmentSystem.Models;
using EmployeeAttendenceManagmentSystem.Models.DTOs;
using EmployeeAttendenceManagmentSystem.Models.Qms;

namespace EmployeeAttendenceManagmentSystem.Controllers
{
    public class AccountController : Controller
    {
        private const int MaxFailedAttempts = 5;
        private static readonly TimeSpan LockoutWindow = TimeSpan.FromMinutes(10);

        private readonly AttendanceDbContext _db = new AttendanceDbContext();   // admins, password overrides
        private readonly QmsDbContext _qms = new QmsDbContext();                // employees live in QMS

        // =====================================================================
        //  SIGN IN / SIGN OUT
        // =====================================================================

        // GET: /Account/Login
        [HttpGet]
        [AllowAnonymous]
        public ActionResult Login(string returnUrl)
        {
            if (User.Identity.IsAuthenticated)
                return RedirectToDashboard(Session["Role"] as string);

            return View(new LoginDto { ReturnUrl = returnUrl });
        }

        // POST: /Account/Login
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public ActionResult Login(LoginDto model)
        {
            if (!ModelState.IsValid)
                return View(model);

            var code = model.EmployeeCode.Trim();
            bool asAdmin = string.Equals(model.LoginAs, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);
            string role = asAdmin ? UserRoles.Admin : UserRoles.Employee;

            if (IsLockedOut(role, code))
            {
                ModelState.AddModelError("", "Too many failed attempts. Try again in a few minutes.");
                model.Password = null;
                return View(model);
            }

            int userId;
            string fullName, department = null;
            string actualRole = role;          // for staff accounts: "Admin" or "SuperAdmin" from the Users table
            bool usingDefault = false;
            bool valid = asAdmin
                ? TryAdminLogin(code, model.Password, out userId, out fullName, out actualRole)
                : TryEmployeeLogin(code, model.Password, out userId, out fullName, out department, out usingDefault);

            if (!valid)
            {
                RegisterFailure(role, code);
                ModelState.AddModelError("", asAdmin
                    ? "Invalid admin ID or password."
                    : "Invalid employee number or password.");
                model.Password = null;
                return View(model);
            }

            ClearFailures(role, code);
            role = actualRole;                 // Admin or SuperAdmin

            FormsAuthentication.SetAuthCookie(code, model.RememberMe);
            Session["UserId"] = userId;
            Session["EmployeeCode"] = code;
            Session["FullName"] = fullName;
            Session["Department"] = department;
            Session["Role"] = role;

            // First login = employee still on the default password (date of birth).
            // This forces the compulsory change-password popup on the home page.
            Session["MustChangePassword"] = (!asAdmin && usingDefault);

            if (!string.IsNullOrEmpty(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
                return Redirect(model.ReturnUrl);

            return RedirectToDashboard(role);
        }

        // POST: /Account/Logout
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult Logout()
        {
            FormsAuthentication.SignOut();
            Session.Clear();
            Session.Abandon();
            return RedirectToAction("Login");
        }

        // =====================================================================
        //  FIRST LOGIN  (compulsory popup on the employee home page)
        // =====================================================================

        // POST: /Account/FirstLoginChangePassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult FirstLoginChangePassword(FirstLoginPasswordDto model)
        {
            var code = Session["EmployeeCode"] as string;
            bool must = (Session["MustChangePassword"] as bool?) ?? false;

            if (code == null || (Session["Role"] as string) != UserRoles.Employee || !must)
                return Json(new { ok = false, message = "This action is not available." });

            if (!ModelState.IsValid)
            {
                var msg = ModelState.Values.SelectMany(v => v.Errors)
                                    .Select(e => e.ErrorMessage).FirstOrDefault();
                return Json(new { ok = false, message = msg ?? "Check the details and try again." });
            }

            var newPassword = model.NewPassword.Trim();
            var emp = _qms.EmployeeMasters.FirstOrDefault(e => e.EmployeeNo == code);
            if (emp == null)
                return Json(new { ok = false, message = "Employee record not found." });

            // the new password must not be the date of birth again
            if (DobHelper.Matches(newPassword, emp.DateOfBirth))
                return Json(new { ok = false, message = "Choose a password different from your date of birth." });

            _qms.SetPassword(emp.EmployeeNo, newPassword);   // writes the QMS Password column
            Session["MustChangePassword"] = false;

            return Json(new { ok = true });
        }

        // =====================================================================
        //  CHANGE PASSWORD  (signed-in SuperAdmin, Admin or Employee)
        // =====================================================================

        // GET: /Account/ChangePassword
        [HttpGet]
        public ActionResult ChangePassword()
        {
            var redirect = RequireSignIn();
            if (redirect != null) return redirect;

            return View(new ChangePasswordDto());
        }

        // POST: /Account/ChangePassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ChangePassword(ChangePasswordDto model)
        {
            var redirect = RequireSignIn();
            if (redirect != null) return redirect;

            if (!ModelState.IsValid)
                return View(model);

            var code = (string)Session["EmployeeCode"];
            var role = (string)Session["Role"];
            var current = model.CurrentPassword.Trim();
            var newPassword = model.NewPassword.Trim();

            if (IsLockedOut("Change", code))
            {
                ModelState.AddModelError("", "Too many wrong attempts. Try again in a few minutes.");
                return View(model);
            }

            if (string.Equals(current, newPassword, StringComparison.Ordinal))
            {
                ModelState.AddModelError("", "The new password must be different from the current one.");
                return View(model);
            }

            bool currentOk;
            if (role == UserRoles.Admin || role == UserRoles.SuperAdmin)
            {
                var admin = _db.Users.FirstOrDefault(u =>
                    u.EmployeeCode == code && u.IsActive &&
                    (u.Role == UserRoles.Admin || u.Role == UserRoles.SuperAdmin));

                currentOk = admin != null && admin.Password == model.CurrentPassword;
                if (currentOk)
                {
                    admin.Password = newPassword;
                    _db.SaveChanges();
                }
            }
            else
            {
                var emp = _qms.EmployeeMasters.FirstOrDefault(e => e.EmployeeNo == code);
                currentOk = emp != null && DobHelper.PasswordMatches(model.CurrentPassword, emp.Password);
                if (currentOk)
                {
                    // the new password must not be the date of birth (the default password)
                    if (DobHelper.Matches(newPassword, emp.DateOfBirth))
                    {
                        ModelState.AddModelError("", "Choose a password different from your date of birth.");
                        return View(model);
                    }

                    _qms.SetPassword(emp.EmployeeNo, newPassword);   // writes the QMS Password column
                    Session["MustChangePassword"] = false;
                }
            }

            if (!currentOk)
            {
                RegisterFailure("Change", code);
                ModelState.AddModelError("", "The current password is not correct.");
                return View(model);
            }

            ClearFailures("Change", code);
            TempData["Success"] = "Your password was changed. Use the new password the next time you sign in.";
            return RedirectToAction("ChangePassword");
        }

        // =====================================================================
        //  FORGOT PASSWORD  (employee, from the sign-in page)
        // =====================================================================

        // GET: /Account/ForgotPassword
        [HttpGet]
        [AllowAnonymous]
        public ActionResult ForgotPassword()
        {
            return View(new ForgotPasswordDto());
        }

        // POST: /Account/ForgotPassword
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public ActionResult ForgotPassword(ForgotPasswordDto model)
        {
            if (!ModelState.IsValid)
                return View(model);

            var code = model.EmployeeNo.Trim();

            if (IsLockedOut("Reset", code))
            {
                ModelState.AddModelError("", "Too many failed attempts. Try again in a few minutes.");
                return View(model);
            }

            // identity check: the date of birth must match the one in QMS
            var emp = _qms.EmployeeMasters.FirstOrDefault(e => e.EmployeeNo == code);
            if (emp == null || !DobHelper.Matches(model.DateOfBirth, emp.DateOfBirth))
            {
                RegisterFailure("Reset", code);
                ModelState.AddModelError("", "We could not verify these details. Check the employee number and date of birth.");
                return View(model);
            }

            _qms.SetPassword(emp.EmployeeNo, model.NewPassword.Trim());   // writes the QMS Password column

            ClearFailures("Reset", code);
            ClearFailures(UserRoles.Employee, code);   // also lift any sign-in lock

            TempData["Success"] = "Your password was reset. Sign in with your new password.";
            return RedirectToAction("Login");
        }

        // =====================================================================
        //  helpers
        // =====================================================================

        // ---------- Admin / SuperAdmin: Users table in the attendance database ----------
        private bool TryAdminLogin(string code, string password, out int id, out string name, out string role)
        {
            id = 0; name = null; role = null;

            var admin = _db.Users.FirstOrDefault(u =>
                u.EmployeeCode == code && u.IsActive &&
                (u.Role == UserRoles.Admin || u.Role == UserRoles.SuperAdmin));

            if (admin == null || admin.Password != password)
                return false;

            admin.LastLoginAt = DateTime.Now;
            _db.SaveChanges();

            id = admin.Id;
            name = admin.FullName;
            role = admin.Role;
            return true;
        }

        // ---------- Employee: QMS EmployeeMaster (EmployeeNo + Password column) ----------
        private bool TryEmployeeLogin(string employeeNo, string typedPassword,
                                      out int id, out string name, out string department,
                                      out bool usingDefault)
        {
            id = 0; name = null; department = null; usingDefault = false;

            var emp = _qms.EmployeeMasters.FirstOrDefault(e => e.EmployeeNo == employeeNo);

            if (emp == null || !DobHelper.PasswordMatches(typedPassword, emp.Password))
                return false;

            id = emp.Id;
            name = emp.EmployeeName;
            department = emp.Department;

            // still on the default password (date of birth) = first login
            usingDefault = DobHelper.Matches(typedPassword, emp.DateOfBirth);
            return true;
        }

        private ActionResult RequireSignIn()
        {
            if (Session["EmployeeCode"] == null)
            {
                FormsAuthentication.SignOut();
                return RedirectToAction("Login");
            }
            return null;
        }

        // ---------- Simple lockout ----------
        private static string FailKey(string role, string code)
        {
            return "loginfail:" + role + ":" + code.ToLowerInvariant();
        }

        private static bool IsLockedOut(string role, string code)
        {
            var count = HttpRuntime.Cache[FailKey(role, code)] as int?;
            return count.HasValue && count.Value >= MaxFailedAttempts;
        }

        private static void RegisterFailure(string role, string code)
        {
            var key = FailKey(role, code);
            int count = (HttpRuntime.Cache[key] as int?) ?? 0;
            HttpRuntime.Cache.Insert(key, count + 1, null,
                DateTime.UtcNow.Add(LockoutWindow), System.Web.Caching.Cache.NoSlidingExpiration);
        }

        private static void ClearFailures(string role, string code)
        {
            HttpRuntime.Cache.Remove(FailKey(role, code));
        }

        private ActionResult RedirectToDashboard(string role)
        {
            if (role == UserRoles.SuperAdmin)
                return RedirectToAction("Index", "SuperAdminDashboard");

            if (role == UserRoles.Admin)
                return RedirectToAction("Index", "AdminDashboard");

            return RedirectToAction("Index", "EmployeeDashboard");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _db.Dispose();
                _qms.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}